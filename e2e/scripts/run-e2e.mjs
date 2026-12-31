import { spawn } from 'node:child_process';
import { randomUUID } from 'node:crypto';
import { access, readdir, readFile } from 'node:fs/promises';
import net from 'node:net';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import {
  formatDotnetConnection,
  openClient,
  parsePostgresConnection,
  quoteIdentifier,
} from './postgres.mjs';
import { credentials, seedE2e } from './seed.mjs';

const here = path.dirname(fileURLToPath(import.meta.url));
const root = path.resolve(here, '..', '..');
const startedAt = Date.now();
let databaseName = null;
let apiProcess = null;
let frontendProcess = null;

function run(command, args, options = {}) {
  return new Promise((resolve, reject) => {
    const child = spawn(command, args, {
      cwd: options.cwd ?? root,
      env: { ...process.env, ...(options.env ?? {}) },
      stdio: options.capture ? ['ignore', 'pipe', 'pipe'] : 'inherit',
      shell: false,
    });
    let stdout = '';
    let stderr = '';
    if (options.capture) {
      child.stdout.on('data', (chunk) => {
        stdout += chunk;
      });
      child.stderr.on('data', (chunk) => {
        stderr += chunk;
      });
    }
    child.on('error', reject);
    child.on('exit', (code, signal) => {
      if (code === 0) resolve({ code, stdout, stderr });
      else reject(
        new Error(
          `${command} ${args.join(' ')} failed (${signal ?? code}).\n${stdout}${stderr}`,
        ),
      );
    });
  });
}

function start(command, args, options) {
  const child = spawn(command, args, {
    cwd: options.cwd ?? root,
    env: { ...process.env, ...(options.env ?? {}) },
    stdio: ['ignore', 'pipe', 'pipe'],
    shell: false,
  });
  child.stdout.on('data', (chunk) => process.stdout.write(`[${options.label}] ${chunk}`));
  child.stderr.on('data', (chunk) => process.stderr.write(`[${options.label}] ${chunk}`));
  return child;
}

async function stop(child, label) {
  if (!child || child.exitCode !== null || child.signalCode !== null) return;
  child.kill('SIGTERM');
  await Promise.race([
    new Promise((resolve) => child.once('exit', resolve)),
    new Promise((resolve) => setTimeout(resolve, 8000)),
  ]);
  if (child.exitCode === null && child.signalCode === null) {
    child.kill('SIGKILL');
    await new Promise((resolve) => child.once('exit', resolve));
  }
  console.log(`${label} stopped.`);
}

async function freePort() {
  return await new Promise((resolve, reject) => {
    const server = net.createServer();
    server.once('error', reject);
    server.listen(0, '127.0.0.1', () => {
      const address = server.address();
      server.close(() => resolve(address.port));
    });
  });
}

async function waitFor(url, child, timeoutMs = 45_000) {
  const deadline = Date.now() + timeoutMs;
  while (Date.now() < deadline) {
    if (child.exitCode !== null) {
      throw new Error(`Process exited before ${url} became ready (${child.exitCode}).`);
    }
    try {
      const response = await fetch(url);
      if (response.ok) return;
    } catch {
      // The process is still starting.
    }
    await new Promise((resolve) => setTimeout(resolve, 300));
  }
  throw new Error(`Timed out waiting for ${url}.`);
}

async function findApiDll() {
  const outputRoot = path.join(root, 'src', 'backend', 'Platform.Api', 'bin');
  const configurations = ['Debug', 'Release'];
  for (const configuration of configurations) {
    const candidateRoot = path.join(outputRoot, configuration);
    try {
      const frameworks = await readdir(candidateRoot);
      for (const framework of frameworks) {
        const candidate = path.join(candidateRoot, framework, 'Platform.Api.dll');
        try {
          await access(candidate);
          return candidate;
        } catch {
          // Try the next framework.
        }
      }
    } catch {
      // Try the next configuration.
    }
  }
  throw new Error('Platform.Api.dll was not produced by dotnet build.');
}

async function applyMigrations(connection) {
  const migrationsDirectory = path.join(root, 'database', 'migrations');
  const files = (await readdir(migrationsDirectory))
    .filter((name) => /^\d{3}_.*\.sql$/.test(name))
    .sort();
  const required = Array.from({ length: 11 }, (_, index) =>
    String(index + 1).padStart(3, '0'));
  for (const number of required) {
    if (!files.some((file) => file.startsWith(`${number}_`))) {
      throw new Error(`Required migration ${number} is missing.`);
    }
  }
  const client = await openClient(connection);
  try {
    for (const file of files) {
      await client.query(await readFile(path.join(migrationsDirectory, file), 'utf8'));
      console.log(`Applied ${file}`);
    }
  } finally {
    await client.end();
  }
}

async function dropDatabase(adminConnection) {
  if (!databaseName) return;
  const client = await openClient(adminConnection);
  try {
    await client.query(
      `SELECT pg_terminate_backend(pid) FROM pg_stat_activity
       WHERE datname = $1 AND pid <> pg_backend_pid()`,
      [databaseName],
    );
    await client.query(`DROP DATABASE IF EXISTS ${quoteIdentifier(databaseName)} WITH (FORCE)`);
    console.log(`Dropped temporary database ${databaseName}.`);
  } finally {
    await client.end();
  }
}

const adminConnection = parsePostgresConnection(
  process.env.PG_TEST_CONNECTION_STRING ?? process.env.PG_CONNECTION_STRING,
);
databaseName = `lowcode_e2e_${randomUUID().replaceAll('-', '').slice(0, 20)}`;
const databaseConnection = { ...adminConnection, database: databaseName };

try {
  const adminClient = await openClient(adminConnection);
  try {
    await adminClient.query(`CREATE DATABASE ${quoteIdentifier(databaseName)}`);
  } finally {
    await adminClient.end();
  }
  console.log(`Created temporary database ${databaseName}.`);
  await applyMigrations(databaseConnection);

  await run('dotnet', [
    'build',
    path.join(root, 'src', 'backend', 'Platform.Api', 'Platform.Api.csproj'),
    '--no-incremental',
    '-v',
    'q',
    '/m:1',
    '/nodeReuse:false',
  ]);
  const apiDll = await findApiDll();
  const apiPort = await freePort();
  const frontendPort = await freePort();
  const apiBaseUrl = `http://127.0.0.1:${apiPort}`;
  const frontendBaseUrl = `http://127.0.0.1:${frontendPort}`;
  const dotnetConnection = formatDotnetConnection(databaseConnection);
  apiProcess = start('dotnet', [apiDll], {
    cwd: root,
    label: 'api',
    env: {
      ASPNETCORE_ENVIRONMENT: 'Development',
      ASPNETCORE_URLS: apiBaseUrl,
      PG_CONNECTION_STRING: dotnetConnection,
      Admin__ApiKey: credentials.admin,
      Admin__OperatorId: randomUUID(),
      Query__CursorSigningKey: 'e2e-cursor-signing-key-0123456789abcdef',
      Operation__Outbox__BackgroundEnabled: 'false',
      Workflow__Timers__BackgroundEnabled: 'false',
    },
  });
  await waitFor(`${apiBaseUrl}/health`, apiProcess);
  console.log(`Real Platform.Api is ready at ${apiBaseUrl}.`);

  const seeded = await seedE2e({
    root,
    apiBaseUrl,
    connection: databaseConnection,
  });
  console.log('Seeded definitions, identities, records, operation, UI, and approval task.');

  const viteCli = path.join(root, 'src', 'frontend', 'node_modules', 'vite', 'bin', 'vite.js');
  frontendProcess = start(
    'node',
    [viteCli, '--host', '127.0.0.1', '--port', String(frontendPort), '--strictPort'],
    {
      cwd: path.join(root, 'src', 'frontend'),
      label: 'frontend',
      env: {
        VITE_E2E: '1',
        VITE_E2E_API_TARGET: apiBaseUrl,
        VITE_E2E_DEPARTMENT_ID: seeded.departmentId,
        VITE_E2E_DEPARTMENT_LABEL: 'E2E 销售部',
      },
    },
  );
  await waitFor(frontendBaseUrl, frontendProcess);
  console.log(`Vite E2E frontend is ready at ${frontendBaseUrl}.`);

  const playwrightCli = path.join(
    root,
    'e2e',
    'node_modules',
    '@playwright',
    'test',
    'cli.js',
  );
  await run(process.execPath, [playwrightCli, 'test', '--config', path.join(root, 'e2e', 'playwright.config.ts')], {
    cwd: path.join(root, 'e2e'),
    env: {
      E2E_FRONTEND_URL: frontendBaseUrl,
      E2E_API_URL: apiBaseUrl,
      E2E_PG_HOST: databaseConnection.host,
      E2E_PG_PORT: String(databaseConnection.port),
      E2E_PG_DATABASE: databaseConnection.database,
      E2E_PG_USER: databaseConnection.user ?? '',
      E2E_PG_PASSWORD: databaseConnection.password ?? '',
      E2E_PG_SSL: databaseConnection.ssl ? '1' : '0',
      E2E_OPERATOR_KEY: seeded.credentials.operator,
      E2E_MANAGER_KEY: seeded.credentials.manager,
      E2E_OUTSIDER_KEY: seeded.credentials.outsider,
      E2E_DEPARTMENT_ID: seeded.departmentId,
      E2E_OPERATOR_ID: seeded.operatorId,
      E2E_MANAGER_ID: seeded.managerId,
      E2E_OUTSIDER_ID: seeded.outsiderId,
      E2E_ORDER_IDS: JSON.stringify(seeded.orderIds),
      E2E_TASK_ID: seeded.taskId,
      E2E_INSTANCE_ID: seeded.instanceId,
      E2E_FORBIDDEN_TASK_ID: seeded.forbiddenTaskId,
      E2E_FORBIDDEN_INSTANCE_ID: seeded.forbiddenInstanceId,
    },
  });
  console.log(`E2E completed in ${((Date.now() - startedAt) / 1000).toFixed(1)}s.`);
} finally {
  await stop(frontendProcess, 'Vite frontend');
  await stop(apiProcess, 'Platform.Api');
  try {
    await dropDatabase(adminConnection);
  } catch (error) {
    console.error('Failed to drop temporary E2E database:', error);
    process.exitCode = 1;
  }
  console.log('E2E process and database cleanup finished.');
}
