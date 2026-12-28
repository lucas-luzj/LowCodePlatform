import { Client } from 'pg';

export function parsePostgresConnection(value) {
  if (!value) {
    throw new Error(
      'PG_TEST_CONNECTION_STRING or PG_CONNECTION_STRING is required for E2E.',
    );
  }
  if (/^postgres(?:ql)?:\/\//i.test(value)) {
    const parsed = new URL(value);
    return {
      host: parsed.hostname,
      port: Number(parsed.port || 5432),
      database: decodeURIComponent(parsed.pathname.replace(/^\//, '') || 'postgres'),
      user: decodeURIComponent(parsed.username),
      password: decodeURIComponent(parsed.password),
      ssl: parsed.searchParams.get('sslmode') === 'require',
    };
  }

  const options = {};
  for (const entry of value.split(';')) {
    const separator = entry.indexOf('=');
    if (separator < 1) {
      continue;
    }
    const key = entry.slice(0, separator).trim().toLowerCase();
    const raw = entry.slice(separator + 1).trim();
    if (key === 'host' || key === 'server') options.host = raw;
    else if (key === 'port') options.port = Number(raw);
    else if (key === 'database' || key === 'db') options.database = raw;
    else if (key === 'username' || key === 'user id' || key === 'user') options.user = raw;
    else if (key === 'password') options.password = raw;
    else if (key === 'ssl mode') options.ssl = raw === 'require';
  }
  return {
    host: options.host ?? '127.0.0.1',
    port: options.port ?? 5432,
    database: options.database ?? 'postgres',
    user: options.user,
    password: options.password,
    ssl: options.ssl ?? false,
  };
}

export function formatDotnetConnection(connection, database = connection.database) {
  const quote = (value) => String(value).replaceAll(';', '\\;');
  return [
    `Host=${quote(connection.host)}`,
    `Port=${connection.port}`,
    `Database=${quote(database)}`,
    connection.user ? `Username=${quote(connection.user)}` : '',
    connection.password ? `Password=${quote(connection.password)}` : '',
    connection.ssl ? 'SSL Mode=Require' : 'SSL Mode=Disable',
  ]
    .filter(Boolean)
    .join(';');
}

export function quoteIdentifier(identifier) {
  if (!/^[a-z][a-z0-9_]{0,62}$/.test(identifier)) {
    throw new Error(`Unsafe PostgreSQL identifier: ${identifier}`);
  }
  return `"${identifier}"`;
}

export async function openClient(connection) {
  const client = new Client(connection);
  await client.connect();
  return client;
}
