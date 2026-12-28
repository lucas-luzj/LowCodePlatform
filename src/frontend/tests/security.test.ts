import { readdirSync, readFileSync, statSync } from 'node:fs';
import path from 'node:path';
import { describe, expect, it } from 'vitest';
import { FORBIDDEN_FIELD_NAMES } from '../src/shared/contracts';

const FRONTEND_DIR = process.cwd();
const REPO_ROOT = path.resolve(FRONTEND_DIR, '../..');
const SRC_DIR = path.join(FRONTEND_DIR, 'src');
const UI_SCHEMA_DIR = path.join(REPO_ROOT, 'definitions/schemas/ui');

const SCANNED_EXTENSIONS = new Set(['.ts', '.vue', '.js', '.css', '.html']);

const DANGEROUS_PATTERNS: Array<{ name: string; pattern: RegExp }> = [
  { name: 'eval 调用', pattern: /\beval\s*\(/ },
  { name: 'new Function', pattern: /\bnew\s+Function\b/ },
  { name: 'Function 构造调用', pattern: /\bFunction\s*\(/ },
  { name: '动态 import()', pattern: /\bimport\s*\(/ },
  { name: 'CommonJS require()', pattern: /\brequire\s*\(/ },
  { name: 'v-html 指令', pattern: /\bv-html\b/ },
  { name: 'innerHTML 赋值', pattern: /\.innerHTML\s*=/ },
  { name: 'document.write', pattern: /document\.write\s*\(/ },
  { name: 'javascript: 伪协议', pattern: /javascript\s*:/i },
  { name: 'setTimeout 字符串参数', pattern: /setTimeout\s*\(\s*['"`]/ },
];

function walkFiles(dir: string, out: string[]): void {
  for (const entry of readdirSync(dir)) {
    const full = path.join(dir, entry);
    const stat = statSync(full);
    if (stat.isDirectory()) {
      if (entry === 'node_modules' || entry === 'dist' || entry === 'coverage') {
        continue;
      }
      walkFiles(full, out);
    } else if (SCANNED_EXTENSIONS.has(path.extname(entry))) {
      out.push(full);
    }
  }
}

function walkJsonFiles(dir: string, out: string[]): void {
  for (const entry of readdirSync(dir)) {
    const full = path.join(dir, entry);
    const stat = statSync(full);
    if (stat.isDirectory()) {
      walkJsonFiles(full, out);
    } else if (entry.endsWith('.json')) {
      out.push(full);
    }
  }
}

function collectKeys(value: unknown, out: Set<string>): void {
  if (Array.isArray(value)) {
    for (const item of value) {
      collectKeys(item, out);
    }
    return;
  }
  if (typeof value !== 'object' || value === null) {
    return;
  }
  for (const [key, child] of Object.entries(value as Record<string, unknown>)) {
    out.add(key);
    collectKeys(child, out);
  }
}

describe('前端源码安全扫描', () => {
  const sourceFiles: string[] = [];
  walkFiles(SRC_DIR, sourceFiles);

  it('源码文件清单非空且包含 app-shell / shared 实现', () => {
    expect(sourceFiles.length).toBeGreaterThan(10);
    const relative = sourceFiles.map((file) => path.relative(FRONTEND_DIR, file).replace(/\\/g, '/'));
    expect(relative).toContain('src/app-shell/App.vue');
    expect(relative).toContain('src/shared/api-client/api-client.ts');
    expect(relative).toContain('src/shared/contracts/validators.ts');
  });

  it('不包含 eval / new Function / 动态 import / v-html 等可执行注入入口', () => {
    const violations: string[] = [];
    for (const file of sourceFiles) {
      const content = readFileSync(file, 'utf8');
      const relative = path.relative(FRONTEND_DIR, file).replace(/\\/g, '/');
      for (const { name, pattern } of DANGEROUS_PATTERNS) {
        if (pattern.test(content)) {
          violations.push(`${relative}: 命中 ${name}`);
        }
      }
    }
    expect(violations).toEqual([]);
  });

  it('不引入数据库驱动或直连数据库访问', () => {
    const forbiddenImports = /from\s+['"](pg|postgres|mysql2?|sqlite3?|mongodb|@prisma\/client|typeorm|knex)['"]/;
    const violations: string[] = [];
    for (const file of sourceFiles) {
      const content = readFileSync(file, 'utf8');
      if (forbiddenImports.test(content)) {
        violations.push(path.relative(FRONTEND_DIR, file).replace(/\\/g, '/'));
      }
    }
    expect(violations).toEqual([]);
  });
});

describe('UI Schema 与合法样例不包含可执行源码字段', () => {
  it('schema 文件与 samples/*.valid.json 的键名均不在禁止集合中', () => {
    const allJsonFiles: string[] = [];
    walkJsonFiles(UI_SCHEMA_DIR, allJsonFiles);
    const files = allJsonFiles.filter((file) => {
      const normalized = file.replace(/\\/g, '/');
      return !normalized.includes('/samples/') || normalized.endsWith('.valid.json');
    });
    expect(files.length).toBeGreaterThanOrEqual(8);
    const violations: string[] = [];
    for (const file of files) {
      const keys = new Set<string>();
      collectKeys(JSON.parse(readFileSync(file, 'utf8')), keys);
      for (const key of keys) {
        if (FORBIDDEN_FIELD_NAMES.has(key.toLowerCase())) {
          violations.push(`${path.relative(REPO_ROOT, file)}: ${key}`);
        }
      }
    }
    expect(violations).toEqual([]);
  });
});
