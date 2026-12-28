import { readdirSync, readFileSync, statSync } from 'node:fs';
import path from 'node:path';
import { describe, expect, it } from 'vitest';

const FRONTEND_DIR = process.cwd();
const UI_RUNTIME_DIR = path.join(FRONTEND_DIR, 'src/ui-runtime');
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

describe('ui-runtime 安全约束', () => {
  const sourceFiles: string[] = [];
  walkFiles(UI_RUNTIME_DIR, sourceFiles);
  const relativeFiles = sourceFiles.map((file) => path.relative(FRONTEND_DIR, file).replace(/\\/g, '/'));

  it('包含 Renderer、Component Registry、L1 与 L2 组件实现', () => {
    expect(relativeFiles).toContain('src/ui-runtime/renderer/RenderPlanRenderer.vue');
    expect(relativeFiles).toContain('src/ui-runtime/renderer/LayoutNodeRenderer.vue');
    expect(relativeFiles).toContain('src/ui-runtime/component-registry/registry.ts');
    expect(relativeFiles).toContain('src/ui-runtime/component-registry/props-validator.ts');
    expect(relativeFiles.some((file) => file.startsWith('src/ui-runtime/components/l1/'))).toBe(true);
    expect(relativeFiles.some((file) => file.startsWith('src/ui-runtime/components/l2/'))).toBe(true);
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

  it('不引用数据库驱动或后端实现', () => {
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
