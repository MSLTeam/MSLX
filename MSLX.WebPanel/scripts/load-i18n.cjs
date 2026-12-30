const fs = require('node:fs');
const path = require('node:path');
const ts = require('typescript');

const dir = path.resolve(__dirname, '../src/i18n');
const catalogs = Object.fromEntries(fs.readdirSync(dir)
  .filter(file => file.endsWith('.json'))
  .map(file => ['./' + file, require(path.join(dir, file))]));

module.exports = function loadI18n(language, extraCatalogs = {}) {
  const exports = {};
  const source = fs.readFileSync(require.resolve('../src/i18n/index.ts'), 'utf8');
  const output = ts.transpileModule(source, {
    compilerOptions: { module: ts.ModuleKind.CommonJS, target: ts.ScriptTarget.ES2020, esModuleInterop: true },
  }).outputText;
  new Function('require', 'exports', 'globalThis', output)(
    name => name === './catalogs' ? { ...catalogs, ...extraCatalogs } : require(name),
    exports,
    { localStorage: { getItem: () => language } },
  );
  return exports;
};
