const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const { test } = require('node:test');
const { parse, babelParse, walk } = require('@vue/compiler-sfc');

const src = path.resolve(__dirname, '../src');

function collectKeys(file, keys) {
  const source = fs.readFileSync(path.join(src, file), 'utf8');
  const names = new Set(['$t']);

  function scan(ast, startLine) {
    if (!ast) return;
    walk(ast, {
      enter(node) {
        if (node.type !== 'CallExpression' || !names.has(node.callee.name)) return;
        const arg = node.arguments[0];
        const location = `src/${file}:${startLine + node.loc.start.line - 1}`;
        let key;
        if (arg?.type === 'StringLiteral') key = arg.value;
        else if (arg?.type === 'TemplateLiteral' && !arg.expressions.length) key = arg.quasis[0].value.cooked;
        else assert.fail(`${location}: 无法核对动态语言键，请使用静态键并通过占位符传参`);
        if (!keys.has(key)) keys.set(key, location);
      },
    });
  }

  function script(content, startLine, lang) {
    const plugins = ['typescript'];
    if (lang?.endsWith('x')) plugins.push('jsx');
    const ast = babelParse(content, { sourceType: 'module', sourceFilename: file, plugins });
    for (const statement of ast.program.body) {
      if (statement.type !== 'ImportDeclaration' || statement.source.value !== '@/i18n') continue;
      for (const spec of statement.specifiers) {
        if (spec.imported?.name === 't') names.add(spec.local.name);
      }
    }
    scan(ast, startLine);
  }

  function template(node) {
    if (node.content?.ast) scan(node.content.ast, node.content.loc.start.line);
    for (const prop of node.props ?? []) {
      // v-for 的可迭代对象单独存放，指令参数和指令值也都可能调用翻译。
      for (const expr of [prop.arg, prop.forParseResult?.source ?? prop.exp]) {
        if (expr?.ast) scan(expr.ast, expr.loc.start.line);
      }
    }
    for (const child of node.children ?? []) template(child);
  }

  if (!file.endsWith('.vue')) return script(source, 1, path.extname(file));
  const { descriptor, errors } = parse(source, { filename: file });
  assert.equal(errors.length, 0, `${file}: ${errors.join('\n')}`);
  for (const block of [descriptor.script, descriptor.scriptSetup]) {
    if (block) script(block.content, block.loc.start.line, block.lang);
  }
  if (descriptor.template) template(descriptor.template.ast);
}

function checkCatalog(locale, keys) {
  const source = fs.readFileSync(path.join(src, 'i18n', locale + '.json'), 'utf8');
  const errors = [];
  // JSON.parse 会覆盖重复键，遍历语法树还能给出词条所在行。
  const seen = new Set();
  const object = babelParse(`(${source})`).program.body[0].expression;
  for (const { key: { value: key }, value, loc } of object.properties) {
    const location = `src/i18n/${locale}.json:${loc.start.line}: ${JSON.stringify(key)}`;
    if (seen.has(key)) errors.push(`${location} 重复定义`);
    if (!keys.has(key)) errors.push(`${location} 未被源码引用`);
    const translation = value.type === 'StringLiteral' && value.value.trim();
    if (!translation || (locale === 'en-US' && /\p{Script=Han}/u.test(key) && translation === key.trim())) {
      errors.push(`${location} 缺少翻译`);
    }
    seen.add(key);
  }
  for (const [key, location] of keys) {
    if (!seen.has(key)) errors.push(`${location}: ${locale}.json 缺少翻译 ${JSON.stringify(key)}`);
  }
  return errors;
}

test('Web source keys and translations stay in sync', () => {
  const keys = new Map();
  for (const file of fs.readdirSync(src, { recursive: true })) {
    if (/\.(?:vue|[jt]sx?)$/.test(file) && !file.endsWith('.d.ts')) collectKeys(file, keys);
  }
  const errors = ['en-US', 'zh-TW'].flatMap(locale => checkCatalog(locale, keys));
  if (errors.length) assert.fail(errors.join('\n'));
});
