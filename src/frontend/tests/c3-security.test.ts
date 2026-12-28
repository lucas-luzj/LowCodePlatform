import { readdirSync, readFileSync, statSync } from 'node:fs';
import path from 'node:path';
import { describe, expect, it } from 'vitest';

const FRONTEND_DIR = process.cwd();
const TARGET_DIR = path.join(FRONTEND_DIR, 'src', 'ui-runtime', 'interaction-runtime');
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
  { name: '直接 fetch 调用', pattern: /\bfetch\s*\(/ },
  { name: 'globalThis.fetch', pattern: /globalThis\.fetch\b/ },
  { name: 'window.fetch', pattern: /window\.fetch\b/ },
  { name: 'XMLHttpRequest 调用', pattern: /\bnew\s+XMLHttpRequest\b/ },
];

const FORBIDDEN_WRITE_PATTERNS: Array<{ name: string; pattern: RegExp }> = [
  { name: 'client.put', pattern: /\bclient\.put\s*\(/ },
  { name: 'client.patch', pattern: /\bclient\.patch\s*\(/ },
  { name: 'client.delete', pattern: /\bclient\.delete\s*\(/ },
  { name: 'client.get', pattern: /\bclient\.get\s*\(/ },
  { name: 'A2 entity CRUD 路径', pattern: /\/api\/v1\/runtime\/entities/ },
  { name: 'A2 record CRUD 路径', pattern: /\/api\/v1\/runtime\/records/ },
  { name: 'A2 query 路径', pattern: /\/api\/v1\/runtime\/query/ },
  { name: 'management 写入路径', pattern: /\/api\/v1\/management\// },
  { name: 'raw SQL 写入', pattern: /\b(insert\s+into|update\s+[a-z_][\w.]*\s+set|delete\s+from)\b/i },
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

describe('C3 Interaction Runtime 静态安全扫描', () => {
  const files = (() => {
    const collected: string[] = [];
    walkFiles(TARGET_DIR, collected);
    return collected.sort();
  })();

  it('扫描目标目录包含 Interaction Runtime 实现文件', () => {
    const relativeFiles = files.map(relative);
    expect(relativeFiles).toContain('src/ui-runtime/interaction-runtime/parse.ts');
    expect(relativeFiles).toContain('src/ui-runtime/interaction-runtime/condition.ts');
    expect(relativeFiles).toContain('src/ui-runtime/interaction-runtime/operation-adapter.ts');
    expect(relativeFiles).toContain('src/ui-runtime/interaction-runtime/runtime.ts');
    expect(relativeFiles).toContain('src/ui-runtime/interaction-runtime/use-interaction.ts');
    expect(relativeFiles).toContain('src/ui-runtime/interaction-runtime/InteractionHost.vue');
  });

  it('不存在 eval/new Function/动态 import/直接 fetch 等可执行入口', () => {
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

  it('不存在绕过 Operation 的 A2 CRUD 写入路径或非 POST 客户端写方法', () => {
    const violations: string[] = [];
    for (const file of files) {
      const content = readFileSync(file, 'utf8');
      for (const { name, pattern } of FORBIDDEN_WRITE_PATTERNS) {
        if (pattern.test(content)) {
          violations.push(`${relative(file)}: ${name}`);
        }
      }
    }
    expect(violations).toEqual([]);
  });

  it('仅 OperationApiAdapter 通过 shared api-client 访问正式 Operation API', () => {
    const apiClientImporters = files
      .filter((file) => /from\s+['"]\.\.\/\.\.\/shared\/api-client['"]/.test(readFileSync(file, 'utf8')))
      .map(relative);
    expect(apiClientImporters).toEqual(['src/ui-runtime/interaction-runtime/operation-adapter.ts']);
    const apiPaths = new Set<string>();
    for (const file of files) {
      const content = readFileSync(file, 'utf8');
      for (const match of content.matchAll(/\/api\/v1\/[a-zA-Z0-9_\-/{}.]*/g)) {
        apiPaths.add(match[0]);
      }
    }
    expect(apiPaths.size).toBeGreaterThan(0);
    for (const apiPath of apiPaths) {
      expect(apiPath.startsWith('/api/v1/runtime/applications/')).toBe(true);
    }
  });
});
