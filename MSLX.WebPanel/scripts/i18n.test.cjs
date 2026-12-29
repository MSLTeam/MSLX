const { test } = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const ts = require('typescript');
const loadI18n = require('./load-i18n.cjs');
const catalogs = { './fr-CA.json': { '示例 {0}': 'test {0}' } };

test('unsupported preferences and missing translations fall back to the Chinese key', () => {
  for (const preference of [undefined, 'zh-CN', 'invalid']) {
    const { locale, t } = loadI18n(preference);
    assert.equal(locale, 'zh-CN');
    assert.equal(t('主节点'), '主节点');
  }
  const { t } = loadI18n('en-US');
  assert.equal(t('节点 {0} · 实例 {1}', ['中文{1}', 0]), 'Node 中文{1} · Instance 0');
  assert.equal(t('缺失词条：{0}', ['a$&b']), '缺失词条：a$&b');
  assert.equal(t('toString'), 'toString');
  const empty = loadI18n('en-US', { './en-US.json': { '主节点': '   ' } });
  assert.equal(empty.t('主节点'), '主节点');
});

test('Traditional Chinese uses the Taiwan catalog and sends its canonical tag', () => {
  for (const preference of ['zh-TW', 'zh_Hant', 'zh-Hant-TW', 'zh-HK', 'zh-MO']) {
    const { languages, locale, languageHeaders, t } = loadI18n(preference);
    assert.equal(locale, 'zh-TW');
    assert.equal(languageHeaders['X-MSLX-Language'], 'zh-TW');
    assert.equal(languages.find(item => item.value === locale).label, '繁體中文');
    assert.equal(t('节点 {0} · 实例 {1}', ['节点名', 0]), '節點 节点名 · 執行個體 0');
    assert.equal(t('缺失词条：{0}', ['中文']), '缺失词条：中文');
  }
  assert.equal(loadI18n('zh-Hans').locale, 'zh-CN');
  assert.equal(loadI18n('zh').locale, 'zh-CN');
});

test('an additional catalog is selectable and missing keys use the Chinese source, not English', () => {
  const { languages, locale, t } = loadI18n('fr-ca', catalogs);
  assert.ok(languages.some(item => item.value === 'fr-CA' && item.label));
  assert.equal(locale, 'fr-CA');
  assert.equal(t('示例 {0}', ['data']), 'test data');
  assert.equal(t('节点 {0} · 实例 {1}', ['A', 1]), '节点 A · 实例 1');
});

test('language subtags fall back consistently with backend MessageCatalog', () => {
  assert.equal(loadI18n('en').locale, 'en-US');
  assert.equal(loadI18n('en-GB').locale, 'en-US');
  assert.equal(loadI18n('fr', catalogs).locale, 'fr-CA');
  assert.equal(loadI18n('fr-BE', catalogs).locale, 'fr-CA');
  assert.equal(loadI18n('de-DE', catalogs).locale, 'zh-CN');
});

test('all translation catalogs preserve interpolation arguments', () => {
  const slots = text => (text.match(/\{\d+\}/g) || []).sort();
  for (const { value: locale } of loadI18n().languages) {
    if (locale === 'zh-CN') continue;
    for (const [key, value] of Object.entries(require('../src/i18n/' + locale + '.json'))) {
      assert.ok(value.trim(), key);
      assert.deepEqual(slots(value), slots(key), key);
    }
  }
});

function loadModule(path, mocks) {
  const source = fs.readFileSync(require.resolve('../src/' + path + '.ts'), 'utf8');
  const output = ts.transpileModule(source, {
    compilerOptions: { module: ts.ModuleKind.CommonJS, target: ts.ScriptTarget.ES2020, esModuleInterop: true },
  }).outputText;
  const exports = {};
  new Function('require', 'exports', output)(name => mocks[name] ?? require(name), exports);
  return exports;
}

for (const language of ['zh-CN', 'zh-TW', 'en-US', 'fr-CA']) {
  test(language + ': login, node requests, SignalR negotiation and WebSocket use the same language', async () => {
    const baseUrl = 'https://primary.example';
    const secondary = 'https://secondary.example';
    const i18n = loadI18n(language, catalogs);
    const targets = {
      getPageNodeId: () => 'local',
      getNodeTarget: () => ({ baseUrl: secondary }),
      getNodeToken: async () => 'secondary-token',
    };
    const { getHubUrl, getHubOptions } = loadModule('utils/hub', {
      '@/i18n': i18n, './nodeTarget': targets,
      '@/store': { useUserStore: () => ({ baseUrl, token: 'primary-token' }) },
    });
    const url = getHubUrl('/api/hubs/instanceControlHub?id=42', 'secondary');
    const params = new URL(url).searchParams;
    assert.equal(params.get('lang'), language);
    assert.equal(params.get('id'), '42');
    assert.equal(params.get('x-node-id'), 'secondary');
    assert.equal(params.has('x-user-token'), false);
    assert.equal(getHubOptions(url).headers['Accept-Language'], language);
    assert.equal(getHubOptions(url).headers['X-MSLX-Language'], language);
    assert.equal(await getHubOptions(url).accessTokenFactory(), 'secondary-token');

    const axios = loadModule('utils/request/Axios', {
      '@/i18n': i18n, './AxiosCancel': loadModule('utils/request/AxiosCancel', {}),
    });
    const { request } = loadModule('utils/request/index', {
      '@/i18n': i18n, '@/config/global': { BASE_URL_NAME: 'base', TOKEN_NAME: 'token' },
      '@/utils/nodeTarget': targets, './Axios': axios, './utils': loadModule('utils/request/utils', {}),
      '@/store/modules/node': { useNodeStore: () => ({ fetchNodes: async () => {} }) },
    });
    global.window = { location: { origin: baseUrl } };
    global.localStorage = { getItem: key => key === 'base' ? baseUrl : 'primary-token' };
    const adapter = async config => ({ config, status: 200, data: { headers: config.headers } });
    const login = await request.post({ url: '/api/auth/login', baseURL: 'https://other.example', adapter });
    assert.equal(login.headers.get('Accept-Language'), language);
    assert.equal(login.headers.get('X-MSLX-Language'), language);
    assert.equal(login.headers.has('x-user-token'), false);
    const ping = await request.get({ url: '/api/ping', baseURL: 'https://other.example', adapter });
    assert.equal(ping.headers.get('X-MSLX-Language'), language);
    const primary = await request.get({ url: '/api/docker/images', adapter });
    assert.equal(primary.headers.get('X-MSLX-Language'), language);
    const node = await request.get({ url: '/api/instance/list', adapter }, { targetNodeId: 'secondary' });
    assert.equal(node.headers.get('Accept-Language'), language);
    assert.equal(node.headers.get('X-MSLX-Language'), language);
    assert.equal(node.headers.get('x-user-token'), 'secondary-token');
    for (const external of [
      { url: 'https://external.example/api/plugins/list' },
      { url: '/api/frp/userInfo', baseURL: 'https://external.example' },
    ]) {
      const result = await request.get({ ...external, adapter });
      assert.equal(result.headers.has('X-MSLX-Language'), false);
      assert.equal(result.headers.has('x-user-token'), false);
    }
  });
}
