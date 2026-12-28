import { readdirSync, readFileSync, statSync } from 'node:fs';
import path from 'node:path';
import { describe, expect, it } from 'vitest';

const FRONTEND_DIR = process.cwd();
const SRC_DIR = path.join(FRONTEND_DIR, 'src', 'ui-runtime');
const TARGET_DIRS = ['data-adapters', 'list', 'form', 'detail'];
const SCANNED_EXTENSIONS = new Set(['.ts', '.vue', '.js']);

const EXECUTION_PATTERNS: Array<{ name: string; pattern: RegExp }> = [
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

const SQL_PATTERNS: Array<{ name: string; pattern: RegExp }> = [
  { name: 'SQL SELECT ... FROM', pattern: /\bselect\b[\s\S]{0,200}\bfrom\b/i },
  { name: 'SQL INSERT INTO', pattern: /\binsert\s+into\b/i },
  { name: 'SQL UPDATE ... SET', pattern: /\bupdate\s+[a-z_][\w.]*\s+set\b/i },
  { name: 'SQL DELETE FROM', pattern: /\bdelete\s+from\b/i },
  { name: 'SQL CREATE TABLE', pattern: /\bcreate\s+table\b/i },
  { name: 'SQL DROP TABLE', pattern: /\bdrop\s+table\b/i },
  { name: 'SQL ALTER TABLE', pattern: /\balter\s+table\b/i },
];

function walkFiles(dir: string, out: string[]): void {
  for (const entry of readdirSync(dir)) {
    const full = path.join(dir, entry);
    const stat = statSync(full);
    if (stat.isDirectory()) {
      walkFiles(full, out);
    } else if (SCANNED_EXTENSIONS.has(path.extname(entry))) {
      out.push(full);
    }
  }
}

function relative(file: string): string {
  return path.relative(FRONTEND_DIR, file).replace(/\\/g, '/');
}

function collectTargetFiles(): string[] {
  const files: string[] = [];
  for (const dir of TARGET_DIRS) {
    walkFiles(path.join(SRC_DIR, dir), files);
  }
  return files.sort();
}

describe('C2 数据层静态安全扫描', () => {
  const files = collectTargetFiles();

  it('目标目录包含 data-adapters/list/form/detail 的实现文件', () => {
    expect(files.length).toBeGreaterThan(10);
    const relativeFiles = files.map(relative);
    expect(relativeFiles).toContain('src/ui-runtime/data-adapters/bqm-query-adapter.ts');
    expect(relativeFiles).toContain('src/ui-runtime/list/ListRenderer.vue');
    expect(relativeFiles).toContain('src/ui-runtime/form/FormRenderer.vue');
    expect(relativeFiles).toContain('src/ui-runtime/detail/DetailView.vue');
  });

  it('不存在 eval/new Function/动态 import 等可执行入口', () => {
    const violations: string[] = [];
    for (const file of files) {
      const content = readFileSync(file, 'utf8');
      for (const { name, pattern } of EXECUTION_PATTERNS) {
        if (pattern.test(content)) {
          violations.push(`${relative(file)}: ${name}`);
        }
      }
    }
    expect(violations).toEqual([]);
  });

  it('不存在 SQL 字符串拼接或 SQL 语句构造', () => {
    const violations: string[] = [];
    for (const file of files) {
      const content = readFileSync(file, 'utf8');
      for (const { name, pattern } of SQL_PATTERNS) {
        if (pattern.test(content)) {
          violations.push(`${relative(file)}: ${name}`);
        }
      }
    }
    expect(violations).toEqual([]);
  });

  it('不引入数据库驱动，list/form/detail 不直接拼接运行时 API 路径', () => {
    const dbDrivers = /from\s+['"](pg|postgres|mysql2?|sqlite3?|mongodb|@prisma\/client|typeorm|knex)['"]/;
    const violations: string[] = [];
    for (const file of files) {
      const content = readFileSync(file, 'utf8');
      if (dbDrivers.test(content)) {
        violations.push(`${relative(file)}: 数据库驱动导入`);
      }
      const rel = relative(file);
      const isAdapter = rel.startsWith('src/ui-runtime/data-adapters/');
      if (!isAdapter && content.includes('/api/v1/runtime')) {
        violations.push(`${relative(file)}: 直接拼接运行时 API 路径`);
      }
    }
    expect(violations).toEqual([]);
  });

  it('data-adapters 不反向依赖 list/form/detail，保证分层单向', () => {
    const adapterFiles = files.filter((file) => relative(file).startsWith('src/ui-runtime/data-adapters/'));
    expect(adapterFiles.length).toBeGreaterThan(0);
    const violations: string[] = [];
    for (const file of adapterFiles) {
      const content = readFileSync(file, 'utf8');
      if (/from\s+['"]\.\.\/(list|form|detail)/.test(content)) {
        violations.push(relative(file));
      }
    }
    expect(violations).toEqual([]);
  });
});
