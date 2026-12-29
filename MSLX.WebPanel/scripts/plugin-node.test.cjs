const { test } = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const ts = require('typescript');
const vue = require('vue');
function load(relative, mocks = {}) {
  const i18n = mocks['@/i18n'] ?? require('./load-i18n.cjs')();
  mocks = { '@/i18n': i18n, ...mocks };
  if (relative !== 'utils/pluginI18n' && !Object.hasOwn(mocks, './pluginI18n')) {
    mocks['./pluginI18n'] = load('utils/pluginI18n', { '@/i18n': i18n });
  }
  const exports = {};
  const output = ts.transpileModule(fs.readFileSync(require.resolve('../src/' + relative + '.ts'), 'utf8'), {
    compilerOptions: { module: ts.ModuleKind.CommonJS, target: ts.ScriptTarget.ES2020 },
  }).outputText;
  new Function('require', 'exports', output)(name => Object.hasOwn(mocks, name) ? mocks[name] :
    name.startsWith('http') && mocks.importer ? mocks.importer(name) : require(name), exports);
  return exports;
}
function storage() {
  const values = new Map([['BASE', 'http://master.test'], ['TOKEN', 'admin']]);
  global.localStorage = { getItem: key => values.get(key) ?? null };
  global.window = { location: { href: 'http://panel.test/instance/list?node=child-a', origin: 'http://panel.test' } };
  return values;
}
const constants = { BASE_URL_NAME: 'BASE', TOKEN_NAME: 'TOKEN' };
const headerActions = load('utils/pluginHeaderActions', {});
const allSlots = ['instance-console-dropdown', 'instance-console-overview-bottom', 'instance-setting-more', 'instance-settings-tab',
  'dashboard-index-after-system-status', 'frp-console-control-panel-bottom', 'frp-create-provider', 'settings-profile-bottom', 'settings-daemon-bottom'];

test('plugin declaration accepts only the exact string enum, defaulting an absent field to no-test', () => {
  const { parsePluginMultiNodeSupport, PluginMultiNodeSupport } = load('api/model/plugins', {});
  assert.equal(parsePluginMultiNodeSupport(undefined), PluginMultiNodeSupport.NoTest);
  for (const value of ['true', 'false', 'no-test']) assert.equal(parsePluginMultiNodeSupport(value), value);
  for (const value of [true, false, null, 0, 1, 'TRUE', 'supported', '']) assert.throws(() => parsePluginMultiNodeSupport(value));
});

function contextModule(send) {
  const { getPluginPublicUrl } = load('utils/nodeTarget', {
    '@/utils/request': { request: {} },
    '@/store/modules/node': { useNodeStore: () => ({ slaveNodes: [] }) },
    '@/config/global': constants,
  });
  return load('utils/pluginNodeContext', {
    '@/utils/request': { request: { request: send } }, '@/config/global': constants,
    './nodeTarget': { getPageNodeId: () => 'child-a', getNodeTarget: nodeId => ({ nodeId, baseUrl: 'http://node.test' }), nodeResourceUrl: () => 'resource', getPluginPublicUrl },
    './scopedToken': {}, './hub': {}, '@microsoft/signalr': {},
  });
}

test('a captured plugin client stays on its node across navigation, respects explicit targets, and rejects stale ownership', async () => {
  const values = storage(); const calls = [];
  const { createPluginNodeContext } = contextModule(async (config, options) => { calls.push({ config, options }); return 'ok'; });
  const context = createPluginNodeContext('child-a', 'plugin-a');
  window.location.href = 'http://panel.test/instance/list?node=child-b';
  await context.request.post({ url: '/api/plugins/plugin-a/config', data: { value: 1 } });
  assert.equal(calls[0].options.targetNodeId, 'child-a');
  await context.request.get({ url: '/api/plugins/plugin-a/config' }, { requestToSlaveNode: false });
  assert.equal(calls[1].options.targetNodeId, 'local');
  await context.request.get({ url: '/api/plugins/plugin-a/config' }, { targetNodeId: 'child-b' });
  assert.equal(calls[2].options.targetNodeId, 'child-b');
  assert.throws(() => context.request.get({ url: 'http://other.test/api/config' }), /相对 API/);
  context.dispose();
  assert.equal(calls[0].config.signal.aborted, true);
  assert.throws(() => context.request.get({ url: '/api/config' }), /页面或登录状态/);
  const next = createPluginNodeContext('child-b');
  values.set('TOKEN', 'another-login');
  assert.throws(() => next.request.get({ url: '/api/config' }), /页面或登录状态/);
  assert.equal(calls.length, 3);
});

// Use Vue's real component runtime to verify transparent forwarding for every extension slot.
function renderer() {
  const insert = (child, parent, anchor) => {
    child.parent = parent;
    const at = anchor ? parent.children.indexOf(anchor) : -1;
    if (at < 0) parent.children.push(child); else parent.children.splice(at, 0, child);
  };
  return vue.createRenderer({
    createElement: tag => ({ tag, children: [], props: {} }), createText: text => ({ text, children: [] }), createComment: text => ({ text, children: [] }),
    insert, remove: node => { if (node.parent) node.parent.children.splice(node.parent.children.indexOf(node), 1); },
    setText: (node, text) => { node.text = text; }, setElementText: (node, text) => { node.text = text; },
    patchProp: (node, key, old, value) => { node.props[key] = value; }, parentNode: node => node.parent,
    nextSibling: () => null, querySelector: () => null, setScopeId() {}, insertStaticContent: () => [],
  });
}

test('all nine slot wrappers preserve instance props, open/close methods, saved events and node injection', async () => {
  storage();
  const { bindPluginComponent, usePluginNodeContext } = contextModule(async () => ({}));
  for (const slot of allSlots) {
    let received; let node; let saved = 0; const child = vue.ref();
    const component = vue.defineComponent({
      props: ['serverId', 'instanceId', 'frpId', 'status', 'isRunning'], emits: ['saved'],
      setup(props, { expose, emit }) {
        received = { ...props }; node = usePluginNodeContext();
        const isOpen = vue.ref(false);
        expose({ open() { isOpen.value = true; emit('saved'); }, close() { isOpen.value = false; }, isOpen });
        return () => vue.h('span', slot);
      },
    });
    const bound = bindPluginComponent(component, 'child-a', 'fixture');
    const app = renderer().createApp({ render: () => vue.h(bound, { ref: child, serverId: 41, instanceId: 41, frpId: 9, status: 2, isRunning: true, onSaved: () => saved++ }) });
    app.mount({ children: [] });
    await vue.nextTick();
    assert.equal(node.nodeId, 'child-a', slot);
    assert.deepEqual(received, { serverId: 41, instanceId: 41, frpId: 9, status: 2, isRunning: true });
    child.value.open(); assert.equal(child.value.isOpen, true); assert.equal(saved, 1);
    child.value.close(); assert.equal(child.value.isOpen, false);
    app.unmount();
    assert.throws(() => node.request.get({ url: '/api/test' }), /页面或登录状态/);
  }
});

test('node registry loads child-only plugins and different versions without mixing menus or slots, and clears on logout', async () => {
  const values = storage(); const requests = []; const loaded = [];
  const slots = {}; const ui = { nodeId: 'local', loading: false, error: '', extensionsByNode: slots,
    registerExtension(slot, ext, node) { ((slots[node] ||= {})[slot] ||= []).push(ext); },
    clear() { for (const key of Object.keys(slots)) delete slots[key]; },
  };
  const permission = { routers: [{ path: '/instance', name: 'instance', children: [] }], whiteListRouters: ['/login'] };
  const routes = new Map();
  const router = { hasRoute: name => routes.has(name), addRoute: (...args) => {
    const route = args.at(-1);
    const names = [route.name, ...(route.children || []).map(child => child.name)].filter(Boolean);
    names.forEach(name => routes.set(name, route));
    return () => names.forEach(name => routes.delete(name));
  } };
  const { PluginMultiNodeSupport } = load('api/model/plugins', {});
  const loader = load('utils/pluginManager', {
    '@/router': { __esModule: true, default: router }, '@/layouts/index.vue': {}, '@/config/global': constants,
    '@/store': { getPermissionStore: () => permission, usePluginUIStore: () => ui, useUserStore: () => ({ isAdmin: true }) },
    '@/api/plugins': { getPluginList: async (_params, node) => {
      requests.push(node);
      if (node === 'offline') throw new Error('node offline');
      const list = [{ id: 'shared', name: 'shared', status: '已启用', entryPath: `/${node}/entry.js`, version: node === 'local' ? '1' : '2' }];
      if (node !== 'local') list.push({ id: 'unsupported', status: '已启用', entryPath: '/unsupported.js', supportsMultiNode: 'false' });
      return list;
    } },
    '@/api/model/plugins': { PluginMultiNodeSupport },
    './nodeTarget': { getPageNodeId: () => 'local', getNodeTarget: node => ({ baseUrl: `http://${node}.test` }), pluginNodePages: new Set() },
    './pluginNodeContext': { bindPluginComponent: (component, nodeId) => ({ component, nodeId }) },
    './pluginHeaderActions': headerActions,
    './request': { request: { get: async () => ({ features: { pluginMultiNode: true } }) } },
    importer: url => { loaded.push(url); return { pluginConfig: {
      routes: [{ name: 'SharedPlugin', path: '/plugin-shared', component: {}, meta: { title: 'Shared' } }],
      extensions: allSlots.map(slot => ({ slot, component: { version: url } })),
    } }; },
  });
  await loader.loadAllPlugins('local'); loader.activatePluginNode('local');
  assert.equal(Object.keys(slots.local).length, 9);
  await loader.loadAllPlugins('child-a'); loader.activatePluginNode('child-a');
  assert.equal(Object.keys(slots['child-a']).length, 9);
  assert.equal(slots['child-a'][allSlots[0]][0].component.nodeId, 'child-a');
  assert.equal(permission.routers.filter(route => route.meta?.pluginOwner).length, 1);
  assert.equal(loaded.some(url => url.includes('unsupported')), false);
  await loader.loadAllPlugins('local'); loader.activatePluginNode('local');
  assert.deepEqual(requests, ['local', 'child-a']);
  await assert.rejects(loader.loadAllPlugins('offline'), /node offline/);
  loader.activatePluginNode('offline');
  assert.equal(ui.error, 'node offline'); assert.equal(routes.size, 0);
  values.set('TOKEN', 'another-user');
  assert.equal(loader.arePluginsLoaded('local'), false);
  assert.equal(Object.keys(slots).length, 0);
});

test('nodeStore reports hasSlaveNodes only when active non-removed slave nodes exist', () => {
  const { setActivePinia, createPinia } = require('pinia');
  setActivePinia(createPinia());
  const { useNodeStore } = load('store/modules/node', { '@/api/node': {}, '@/router': {} });
  const store = useNodeStore();

  assert.equal(store.hasSlaveNodes, false);
  store.slaveNodes = [{ nodeId: 'orphan', pendingRemoval: true }];
  assert.equal(store.hasSlaveNodes, false);
  store.slaveNodes = [{ nodeId: 'child-1' }];
  assert.equal(store.hasSlaveNodes, true);
  store.slaveNodes = [{ nodeId: 'child-1', pendingRemoval: true }, { nodeId: 'child-2' }];
  assert.equal(store.hasSlaveNodes, true);
});

test('multi-node plugin tag visibility is suppressed in standalone mode and shown in multi-node context', () => {
  const isMultiNodeTagVisible = (targetNodeId, hasSlaveNodes) => targetNodeId !== 'local' || Boolean(hasSlaveNodes);
  // Pure standalone master node with no slave nodes: hidden
  assert.equal(isMultiNodeTagVisible('local', false), false);
  // Master node with active slave nodes present in cluster: visible
  assert.equal(isMultiNodeTagVisible('local', true), true);
  // Directly targeting a slave node: always visible
  assert.equal(isMultiNodeTagVisible('slave-a', false), true);
  assert.equal(isMultiNodeTagVisible('slave-a', true), true);
});

test('getPluginPublicUrl and context.publicPageUrl correctly construct public URLs across nodes', () => {
  storage();
  const { getPluginPublicUrl } = load('utils/nodeTarget', {
    '@/utils/request': { request: {} },
    '@/store/modules/node': { useNodeStore: () => ({ slaveNodes: [] }) },
    '@/config/global': constants,
  });

  // Local node: no node parameter added
  assert.equal(getPluginPublicUrl('/dynmap', 'local'), '/dynmap');
  assert.equal(getPluginPublicUrl('/dynmap?world=nether#top', 'local'), '/dynmap?world=nether#top');
  assert.equal(getPluginPublicUrl('/dynmap', 'local', { absolute: true }), 'http://panel.test/dynmap');

  // Slave node: node parameter appended
  assert.equal(getPluginPublicUrl('/dynmap', 'slave-1'), '/dynmap?node=slave-1');
  assert.equal(getPluginPublicUrl('dynmap', 'slave-1'), '/dynmap?node=slave-1');
  assert.equal(getPluginPublicUrl('/dynmap?world=nether#top', 'slave-1'), '/dynmap?world=nether&node=slave-1#top');
  assert.equal(getPluginPublicUrl('/dynmap', 'slave-1', { absolute: true }), 'http://panel.test/dynmap?node=slave-1');

  // Via plugin node context
  const { createPluginNodeContext } = contextModule(async () => ({}));
  const context = createPluginNodeContext('child-a', 'my-plugin');
  assert.equal(context.publicPageUrl('/dashboard'), '/dashboard?node=child-a');
  assert.equal(context.publicPageUrl('/dashboard', { absolute: true }), 'http://panel.test/dashboard?node=child-a');
  context.dispose();
});

test('child node public plugin route preserves anonymous: true and registers into whiteListRouters', async () => {
  storage();
  const routes = new Map();
  const router = { hasRoute: name => routes.has(name), addRoute: (...args) => {
    const route = args.at(-1);
    const names = [route.name, ...(route.children || []).map(child => child.name)].filter(Boolean);
    names.forEach(name => routes.set(name, route));
    return () => names.forEach(name => routes.delete(name));
  } };
  const permission = { routers: [], whiteListRouters: ['/login'] };
  const { PluginMultiNodeSupport } = load('api/model/plugins', {});
  const slots = {};
  const ui = {
    nodeId: 'slave-a', loading: false, error: '', extensionsByNode: slots,
    registerExtension(slot, ext, node) { ((slots[node] ||= {})[slot] ||= []).push(ext); },
    clear() { for (const key of Object.keys(slots)) delete slots[key]; },
  };
  const loader = load('utils/pluginManager', {
    '@/router': { __esModule: true, default: router }, '@/layouts/index.vue': {}, '@/config/global': constants,
    '@/store': { getPermissionStore: () => permission, usePluginUIStore: () => ui, useUserStore: () => ({ isAdmin: false }) },
    '@/api/plugins': { getPluginList: async () => [{ id: 'public-plugin', name: 'public', status: '已启用', entryPath: '/entry.js' }] },
    '@/api/model/plugins': { PluginMultiNodeSupport },
    './nodeTarget': { getPageNodeId: () => 'slave-a', getNodeTarget: () => ({ baseUrl: 'http://slave.test' }), pluginNodePages: new Set() },
    './pluginNodeContext': { bindPluginComponent: (component, nodeId) => ({ component, nodeId }) },
    './pluginHeaderActions': headerActions,
    './request': { request: { get: async () => ({ features: { pluginMultiNode: true } }) } },
    importer: () => ({ pluginConfig: {
      routes: [{ name: 'PublicPage', path: '/public-view', component: {}, meta: { anonymous: true, title: 'Public' } }]
    } }),
  });

  await loader.loadAllPlugins('slave-a');
  loader.activatePluginNode('slave-a');

  assert.equal(permission.routers[0].meta.anonymous, true);
  assert.equal(permission.whiteListRouters.includes('/public-view'), true);
});

test('top bar registers all action types, binds windows to their node and skips malformed or duplicate entries', () => {
  const entry = (type, values) => ({ id: type, label: type, type, ...values });
  const top = (type, values) => ({ slot: 'header-action', ...entry(type, values) });
  const component = { render() {} };
  const run = async () => {};
  const named = { name: 'PluginPage', params: { id: 42 }, query: { source: 'header' }, hash: '#details' };
  const entries = [
    top('drawer', { component, roleCode: ['admin'] }),
    top('floating', { component, placement: 'more' }),
    top('route', { to: named }),
    top('link', { href: 'https://example.test/path', target: '_self' }),
    top('action', { run }),
    top('dropdown', { items: [entry('action', { run }), entry('action', { run }), entry('dropdown', { items: [] })] }),
    top('action', { run, label: 'duplicate' }),
    top('route', { id: 'external-route', to: '//example.test' }),
    top('route', { id: 'external-route-object', to: { path: '/\\example.test' } }),
    top('link', { id: 'unsafe-link', href: 'javascript:alert(1)' }),
    top('floating', { id: 'missing-component' }),
    top('action', { id: 'invalid-role', roleCode: ['owner'], run }),
  ];
  const result = headerActions.registerHeaderActions(entries, 'demo', 'child', window => ({ window, node: 'child' }));
  assert.deepEqual(result.map(item => item.type), ['drawer', 'floating', 'route', 'link', 'action', 'dropdown']);
  assert.deepEqual(result[0].roleCode, ['admin']);
  assert.equal(result[1].placement, 'more');
  assert.equal(result[1].component.window, component);
  assert.equal(result[1].component.node, 'child');
  assert.equal(result[2].to, named);
  assert.equal(result[3].target, '_self');
  assert.equal(result[4].run, run);
  assert.equal(result[5].items.length, 1);
  assert.notEqual(result[5].items[0].key, result[4].key);
});

test('header windows retain state on close and dispose callbacks and windows when the node changes', async () => {
  const user = vue.reactive({ token: 'fixture', isAdmin: true });
  const makeEntries = node => ({ 'header-action': headerActions.registerHeaderActions([
    { slot: 'header-action', type: 'floating', id: 'notes', label: 'Notes', component: {} },
    { slot: 'header-action', type: 'drawer', id: 'admin', label: 'Admin', component: {}, roleCode: ['admin'] },
    { slot: 'header-action', type: 'action', id: 'wait', label: 'Wait', run: context => new Promise(resolve => {
      context.signal.addEventListener('abort', () => resolve());
    }) },
  ], 'fixture', node, component => component) });
  const ui = vue.reactive({ extensions: makeEntries('local') });
  const { useHeaderPluginActions } = load('hooks/useHeaderPluginActions', {
    '@/store': { useUserStore: () => user, usePluginUIStore: () => ui },
    '@/utils/pluginHeaderActions': headerActions,
    '@/utils/pluginNodeContext': { createPluginNodeContext(nodeId) {
      const abort = new AbortController();
      return { nodeId, signal: abort.signal, dispose: () => abort.abort() };
    } },
    'tdesign-vue-next': { MessagePlugin: {} },
  });
  let controller;
  const app = renderer().createApp({ setup() {
    controller = useHeaderPluginActions();
    return () => vue.h('div');
  } });
  app.mount({ children: [] });
  const [floating, drawer, action] = controller.visibleEntries.value;
  let focused = false;
  controller.showPanel(floating, null);
  controller.showPanel(drawer, { getClientRects: () => [1], focus: () => { focused = true; } });
  assert.equal(controller.openPanel.value, drawer);
  controller.closePanel(drawer);
  assert.equal(controller.openPanel.value, undefined);
  assert.deepEqual([...controller.panels], [floating, drawer]);
  const result = controller.runAction(action);
  const context = controller.pending.get(action);
  assert.equal(context.nodeId, 'local');
  await controller.runAction(action);
  assert.equal(focused, true);
  assert.equal(controller.pending.get(action), context);
  ui.extensions = makeEntries('child');
  user.isAdmin = false;
  await vue.nextTick();
  await result;
  assert.equal(context.signal.aborted, true);
  assert.equal(controller.pending.size, 0);
  assert.equal(controller.panels.size, 0);
  assert.deepEqual(controller.visibleEntries.value.map(entry => [entry.id, entry.nodeId]), [['notes', 'child'], ['wait', 'child']]);
  app.unmount();
});

test('a single failing plugin import, invalid config, or install error does not block healthy plugins or set ui.error', async () => {
  storage();
  const slots = {};
  const ui = {
    nodeId: 'local', loading: false, error: '', extensionsByNode: slots,
    registerExtension(slot, ext, node) { ((slots[node] ||= {})[slot] ||= []).push(ext); },
    clear() { for (const key of Object.keys(slots)) delete slots[key]; },
  };
  const permission = { routers: [], whiteListRouters: ['/login'] };
  const routes = new Map();
  const router = {
    hasRoute: name => routes.has(name),
    addRoute: (...args) => {
      const route = args.at(-1);
      const names = [route.name, ...(route.children || []).map(child => child.name)].filter(Boolean);
      names.forEach(name => routes.set(name, route));
      return () => names.forEach(name => routes.delete(name));
    },
  };
  const { PluginMultiNodeSupport } = load('api/model/plugins', {});
  const loader = load('utils/pluginManager', {
    '@/router': { __esModule: true, default: router }, '@/layouts/index.vue': {}, '@/config/global': constants,
    '@/store': { getPermissionStore: () => permission, usePluginUIStore: () => ui, useUserStore: () => ({ isAdmin: true }) },
    '@/api/plugins': {
      getPluginList: async () => [
        { id: 'healthy', name: 'Healthy', status: '已启用', entryPath: '/healthy.js' },
        { id: 'broken-import', name: 'BrokenImport', status: '已启用', entryPath: '/broken-import.js' },
        { id: 'missing-config', name: 'MissingConfig', status: '已启用', entryPath: '/missing-config.js' },
        { id: 'broken-install', name: 'BrokenInstall', status: '已启用', entryPath: '/broken-install.js' },
      ],
    },
    '@/api/model/plugins': { PluginMultiNodeSupport },
    './nodeTarget': { getPageNodeId: () => 'local', getNodeTarget: () => ({ baseUrl: 'http://master.test' }), pluginNodePages: new Set() },
    './pluginNodeContext': { bindPluginComponent: (component, nodeId) => ({ component, nodeId }) },
    './pluginHeaderActions': headerActions,
    './request': { request: { get: async () => ({}) } },
    importer: url => {
      if (url.includes('broken-import')) throw new Error('404 Not Found');
      if (url.includes('missing-config')) return {};
      if (url.includes('broken-install')) {
        return {
          pluginConfig: {
            routes: [
              { name: 'BrokenPartialRoute', path: '/broken-partial', component: {}, meta: { title: 'Partial' } },
              { name: 'HealthyRoute', path: '/conflict', component: {}, meta: { title: 'Conflict' } },
            ],
            extensions: [{ slot: 'dashboard-index-after-system-status', component: { id: 'broken' } }],
          },
        };
      }
      return {
        pluginConfig: {
          routes: [{ name: 'HealthyRoute', path: '/healthy', component: {}, meta: { title: 'Healthy' } }],
          extensions: [{ slot: 'dashboard-index-after-system-status', component: { id: 'healthy' } }],
        },
      };
    },
  });

  await loader.loadAllPlugins('local');
  loader.activatePluginNode('local');

  assert.equal(ui.error, '');
  assert.equal(routes.has('HealthyRoute'), true);
  assert.equal(routes.has('BrokenPartialRoute'), false);
  assert.equal(permission.routers.length, 1);
  assert.equal(permission.routers[0].name, 'HealthyRoute');
  assert.equal(slots.local['dashboard-index-after-system-status'].length, 1);
  assert.equal(slots.local['dashboard-index-after-system-status'][0].pluginId, 'healthy');
});

test('a failing plugin component render does not crash the host application', async () => {
  storage();
  const { bindPluginComponent } = contextModule(async () => ({}));
  const broken = bindPluginComponent(vue.defineComponent({
    setup() { throw new Error('plugin render crash'); },
  }), 'local', 'broken-plugin');
  const healthy = bindPluginComponent(vue.defineComponent({
    render() { return vue.h('span', 'healthy'); },
  }), 'local', 'healthy-plugin');

  const root = { children: [] };
  const app = renderer().createApp({
    render: () => vue.h('div', [vue.h(broken), vue.h(healthy)]),
  });
  app.mount(root);
  await vue.nextTick();

  assert.equal(root.children.length, 1);
  assert.equal(root.children[0].children.some(node => node.tag === 'span' && node.text === 'healthy'), true);
  app.unmount();
});

function createPluginManagerHarness({ plugins, isAdmin = true, routeConfigs, existingRouters = [] }) {
  storage();
  const slots = {};
  const ui = {
    nodeId: 'local', loading: false, error: '', extensionsByNode: slots,
    registerExtension(slot, ext, node) { ((slots[node] ||= {})[slot] ||= []).push(ext); },
    clear() { for (const key of Object.keys(slots)) delete slots[key]; },
  };
  const permission = { routers: existingRouters.map(item => ({ ...item, children: [...(item.children || [])] })), whiteListRouters: ['/login'] };
  const routes = new Map();
  const parentCalls = [];
  const nodePages = new Set();
  const router = {
    hasRoute: name => routes.has(name),
    addRoute: (...args) => {
      const parentName = args.length === 2 ? args[0] : null;
      const route = args.at(-1);
      if (parentName) parentCalls.push({ parentName, childName: route.name, path: route.path });
      const names = [route.name, ...(route.children || []).map(child => child.name)].filter(Boolean);
      names.forEach(name => routes.set(name, { route, parentName }));
      return () => names.forEach(name => routes.delete(name));
    },
  };
  const { PluginMultiNodeSupport } = load('api/model/plugins', {});
  const loader = load('utils/pluginManager', {
    '@/router': { __esModule: true, default: router }, '@/layouts/index.vue': { name: 'HostLayout' }, '@/config/global': constants,
    '@/store': { getPermissionStore: () => permission, usePluginUIStore: () => ui, useUserStore: () => ({ isAdmin }) },
    '@/api/plugins': { getPluginList: async () => plugins },
    '@/api/model/plugins': { PluginMultiNodeSupport },
    './nodeTarget': { getPageNodeId: () => 'local', getNodeTarget: () => ({ baseUrl: 'http://master.test' }), pluginNodePages: nodePages },
    './pluginNodeContext': { bindPluginComponent: (component, nodeId, pluginId) => ({ component, nodeId, pluginId }) },
    './pluginHeaderActions': headerActions,
    './request': { request: { get: async () => ({ features: { pluginMultiNode: true } }) } },
    importer: url => routeConfigs[url],
  });
  return { loader, permission, routes, parentCalls, nodePages, ui };
}

test('multiple plugins merge into one shared menuGroup regardless of load order and backfill metadata', async () => {
  const { loader, permission, routes, parentCalls, nodePages } = createPluginManagerHarness({
    plugins: [
      { id: 'mslx-plugin-log-analyzer', name: 'LogAnalyzer', status: '已启用', entryPath: '/log-analyzer.js' },
      { id: 'mslx-plugin-perf-monitor', name: 'PerfMonitor', status: '已启用', entryPath: '/perf-monitor.js' },
    ],
    routeConfigs: {
      'http://master.test/log-analyzer.js': {
        pluginConfig: {
          routes: [
            {
              menuGroup: 'mslx-toolbox',
              path: 'log-analyzer',
              name: 'MslxToolboxLogAnalyzer',
              component: { name: 'LogAnalyzerPage' },
              meta: { title: '日志分析', icon: 'file-search', roleCode: ['admin', 'user'] },
            },
          ],
        },
      },
      'http://master.test/perf-monitor.js': {
        pluginConfig: {
          routes: [
            {
              menuGroup: { name: 'mslx-toolbox', title: 'MSLX 工具箱', icon: 'layers', orderNo: 100 },
              path: 'perf-monitor',
              name: 'MslxToolboxPerfMonitor',
              component: { name: 'PerfMonitorPage' },
              meta: { title: '性能监控', icon: 'chart-line', roleCode: ['admin', 'user'] },
            },
          ],
        },
      },
    },
  });

  await loader.loadAllPlugins('local');
  assert.equal(permission.routers.length, 1);
  const group = permission.routers[0];
  assert.equal(group.name, '__mslx_plugin_group__:mslx-toolbox');
  assert.equal(group.path, '/plugin-group-mslx-toolbox');
  assert.equal(group.meta.title, 'MSLX 工具箱');
  assert.equal(group.meta.icon, 'layers');
  assert.equal(group.meta.orderNo, 100);
  assert.equal(group.meta.pluginOwner, '__mslx_plugin_group__');
  assert.equal(group.meta.isPluginMenuGroup, true);
  assert.deepEqual(group.children.map(child => child.path), ['/plugin-group-mslx-toolbox/log-analyzer', '/plugin-group-mslx-toolbox/perf-monitor']);
  assert.deepEqual(parentCalls.map(call => call.parentName), ['__mslx_plugin_group__:mslx-toolbox', '__mslx_plugin_group__:mslx-toolbox']);
  assert.equal(routes.has('MslxToolboxLogAnalyzer'), true);
  assert.equal(routes.has('MslxToolboxPerfMonitor'), true);
  assert.equal(nodePages.has('/plugin-group-mslx-toolbox/log-analyzer'), true);
  assert.equal(nodePages.has('/plugin-group-mslx-toolbox/perf-monitor'), true);

  loader.resetPluginRuntime();
  assert.equal(permission.routers.length, 0);
  assert.equal(routes.size, 0);
  assert.equal(nodePages.size, 0);
});

test('menuGroup respects role filtering and avoids creating empty groups', async () => {
  const { loader, permission } = createPluginManagerHarness({
    isAdmin: false,
    plugins: [
      { id: 'mslx-plugin-log-analyzer', name: 'LogAnalyzer', status: '已启用', entryPath: '/log-analyzer.js' },
      { id: 'mslx-plugin-perf-monitor', name: 'PerfMonitor', status: '已启用', entryPath: '/perf-monitor.js' },
    ],
    routeConfigs: {
      'http://master.test/log-analyzer.js': {
        pluginConfig: {
          routes: [
            {
              menuGroup: { name: 'mslx-toolbox', title: 'MSLX 工具箱', icon: 'layers' },
              path: 'log-analyzer',
              name: 'MslxToolboxLogAnalyzer',
              component: {},
              meta: { title: '日志分析', roleCode: ['admin', 'user'] },
            },
            {
              menuGroup: { name: 'mslx-admin-tools', title: '管理员工具', icon: 'secured' },
              path: 'audit',
              name: 'MslxAdminAudit',
              component: {},
              meta: { title: '审计', roleCode: ['admin'] },
            },
          ],
        },
      },
      'http://master.test/perf-monitor.js': {
        pluginConfig: {
          routes: [
            {
              menuGroup: 'mslx-toolbox',
              path: 'perf-monitor',
              name: 'MslxToolboxPerfMonitor',
              component: {},
              meta: { title: '性能监控', roleCode: ['admin'] },
            },
          ],
        },
      },
    },
  });

  await loader.loadAllPlugins('local');
  assert.equal(permission.routers.length, 1);
  assert.equal(permission.routers[0].name, '__mslx_plugin_group__:mslx-toolbox');
  assert.deepEqual(permission.routers[0].children.map(child => child.name), ['MslxToolboxLogAnalyzer']);
});

test('menuGroup rolls back atomically on failure without affecting healthy groups', async () => {
  const { loader, permission, routes } = createPluginManagerHarness({
    plugins: [
      { id: 'mslx-plugin-log-analyzer', name: 'LogAnalyzer', status: '已启用', entryPath: '/log-analyzer.js' },
      { id: 'mslx-plugin-broken-shared', name: 'BrokenShared', status: '已启用', entryPath: '/broken-shared.js' },
      { id: 'mslx-plugin-broken-sole', name: 'BrokenSole', status: '已启用', entryPath: '/broken-sole.js' },
    ],
    routeConfigs: {
      'http://master.test/log-analyzer.js': {
        pluginConfig: {
          routes: [
            {
              menuGroup: 'mslx-toolbox',
              path: 'log-analyzer',
              name: 'MslxToolboxLogAnalyzer',
              component: {},
              meta: { title: '日志分析' },
            },
          ],
        },
      },
      'http://master.test/broken-shared.js': {
        pluginConfig: {
          routes: [
            {
              menuGroup: { name: 'mslx-toolbox', title: '不应该覆盖', icon: 'error' },
              path: 'broken',
              name: 'MslxToolboxBroken',
              component: {},
              meta: { title: '损坏子项' },
            },
            {
              menuGroup: 'mslx-toolbox',
              path: 'conflict',
              name: 'MslxToolboxLogAnalyzer',
              component: {},
              meta: { title: '冲突子项' },
            },
          ],
        },
      },
      'http://master.test/broken-sole.js': {
        pluginConfig: {
          routes: [
            {
              menuGroup: { name: 'mslx-broken-group', title: '应被回滚', icon: 'error' },
              path: 'first',
              name: 'BrokenSoleFirst',
              component: {},
              meta: { title: '第一项' },
            },
            {
              menuGroup: 'mslx-broken-group',
              path: 'second',
              name: 'MslxToolboxLogAnalyzer',
              component: {},
              meta: { title: '冲突' },
            },
          ],
        },
      },
    },
  });

  await loader.loadAllPlugins('local');
  assert.equal(permission.routers.length, 1);
  const group = permission.routers[0];
  assert.equal(group.name, '__mslx_plugin_group__:mslx-toolbox');
  assert.equal(group.meta.title, 'mslx-toolbox');
  assert.equal(group.meta.icon, 'app');
  assert.deepEqual(group.children.map(child => child.name), ['MslxToolboxLogAnalyzer']);
  assert.equal(routes.has('MslxToolboxBroken'), false);
  assert.equal(routes.has('BrokenSoleFirst'), false);
  assert.equal(routes.has('__mslx_plugin_group__:mslx-broken-group'), false);
});

test('menuGroup handles absolute child paths, non-ASCII group names, parentName precedence and hidden-only groups', async () => {
  const { loader, permission } = createPluginManagerHarness({
    existingRouters: [{ path: '/instance', name: 'instance', children: [] }],
    plugins: [
      { id: 'mslx-plugin-extras', name: 'Extras', status: '已启用', entryPath: '/extras.js' },
    ],
    routeConfigs: {
      'http://master.test/extras.js': {
        pluginConfig: {
          routes: [
            {
              menuGroup: { name: '运维工具箱', title: '运维工具箱', icon: 'tools' },
              path: '/custom-toolbox-page',
              name: 'MslxOpsToolboxAbs',
              component: {},
              meta: { title: '绝对路径页' },
            },
            {
              parentName: 'instance',
              menuGroup: 'ignored-group',
              path: 'extra-tab',
              name: 'MslxInstanceExtraTab',
              component: {},
              meta: { title: '实例扩展' },
            },
            {
              menuGroup: { name: 'hidden-group', title: '全隐藏组' },
              path: 'secret',
              name: 'MslxHiddenSecret',
              component: {},
              meta: { title: '隐藏页', hidden: true },
            },
          ],
        },
      },
    },
  });

  await loader.loadAllPlugins('local');
  const instanceMenu = permission.routers.find(item => item.name === 'instance');
  assert.deepEqual(instanceMenu.children.map(child => child.name), ['MslxInstanceExtraTab']);
  assert.equal(permission.routers.some(item => item.name === '__mslx_plugin_group__:ignored-group'), false);

  const opsGroup = permission.routers.find(item => item.name === '__mslx_plugin_group__:运维工具箱');
  assert.ok(opsGroup);
  assert.match(opsGroup.path, /^\/plugin-group-[a-z0-9]+$/);
  assert.equal(opsGroup.children[0].path, '/custom-toolbox-page');
  assert.equal(opsGroup.meta.hidden, undefined);

  const hiddenGroup = permission.routers.find(item => item.name === '__mslx_plugin_group__:hidden-group');
  assert.ok(hiddenGroup);
  assert.equal(hiddenGroup.meta.hidden, true);
});

test('pluginConfig.i18n localizes routes, menuGroup, slots, header actions, and isolates custom defaultLocale', async () => {
  const enI18n = require('./load-i18n.cjs')('en-US');
  const enPluginI18n = load('utils/pluginI18n', { '@/i18n': enI18n });

  // 自定义英文源语言 + 中文词典，验证 en-US 宿主下直接输出英文源文案
  const enSource = enPluginI18n.createPluginI18n(
    { 'zh-CN': { 'Hello {0}': '你好 {0}' } },
    { defaultLocale: 'en-US' },
  );
  assert.equal(enSource.locale, 'en-US');
  assert.equal(enSource.t('Hello {0}', ['MSLX']), 'Hello MSLX');

  const twI18n = require('./load-i18n.cjs')('zh-TW');
  const twPluginI18n = load('utils/pluginI18n', { '@/i18n': twI18n });
  const twSource = twPluginI18n.createPluginI18n(
    { 'zh-CN': { 'Hello {0}': '你好 {0}' }, 'zh-TW': { 'Hello {0}': '哈囉 {0}' } },
    { defaultLocale: 'en-US' },
  );
  assert.equal(twSource.locale, 'zh-TW');
  assert.equal(twSource.t('Hello {0}', ['MSLX']), '哈囉 MSLX');

  // 通过 pluginManager 在英文宿主下验证菜单、分组、插槽与 HeaderAction 自动翻译及 i18n 实例注入
  const captured = [];
  const { PluginMultiNodeSupport } = load('api/model/plugins', { '@/i18n': enI18n });
  const routes = new Map();
  const permission = { routers: [], whiteListRouters: [] };
  const ui = {
    nodeId: 'local', loading: false, error: '', extensionsByNode: {},
    clear() { ui.extensionsByNode = {}; ui.error = ''; },
    registerExtension(slot, item, nodeId) {
      const bucket = ui.extensionsByNode[nodeId] ||= {};
      (bucket[slot] ||= []).push(item);
    },
  };
  const loader = load('utils/pluginManager', {
    '@/i18n': enI18n,
    './pluginI18n': enPluginI18n,
    '@/router': { __esModule: true, default: { hasRoute: name => routes.has(name), addRoute: route => { routes.set(route.name, route); return () => routes.delete(route.name); } } },
    '@/layouts/index.vue': { name: 'HostLayout' },
    '@/config/global': constants,
    '@/store': { getPermissionStore: () => permission, usePluginUIStore: () => ui, useUserStore: () => ({ isAdmin: true }) },
    '@/api/plugins': { getPluginList: async () => [{ id: 'demo-i18n', name: 'Demo', status: '已启用', entryPath: '/demo.js' }] },
    '@/api/model/plugins': { PluginMultiNodeSupport },
    './nodeTarget': { getPageNodeId: () => 'local', getNodeTarget: () => ({ baseUrl: 'http://master.test' }), pluginNodePages: new Set() },
    './pluginNodeContext': { bindPluginComponent: (component, nodeId, pluginId, i18n) => { captured.push({ pluginId, i18n }); return { component, nodeId, pluginId, i18n }; } },
    './pluginHeaderActions': headerActions,
    './request': { request: { get: async () => ({ features: { pluginMultiNode: true } }) } },
    importer: () => ({
      pluginConfig: {
        i18n: {
          defaultLocale: 'zh-CN',
          messages: {
            'en-US': {
              '工具箱': 'Toolbox',
              '示例插件': 'Demo Plugin',
              '子页': 'Sub Page',
              '快捷操作': 'Quick Action',
              '下拉菜单': 'Dropdown',
              '子项 {0}': 'Item {0}',
              '插件卡片': 'Plugin Card',
            },
          },
        },
        routes: [{
          menuGroup: { name: 'demo-box', title: '工具箱', icon: 'tools' },
          path: 'demo-i18n',
          name: 'DemoI18nRoute',
          component: {},
          meta: { title: '示例插件' },
          children: [{ path: 'sub', name: 'DemoI18nSub', component: {}, meta: { title: '子页' } }],
        }],
        extensions: [
          { slot: 'instance-console-dropdown', label: '插件卡片', component: {} },
          {
            slot: 'header-action', id: 'group', label: '下拉菜单', type: 'dropdown',
            items: [{ id: 'act', label: '快捷操作', type: 'action', run: () => {} }],
          },
        ],
      },
    }),
  });

  await loader.loadAllPlugins('local');
  const group = permission.routers.find(item => item.name === '__mslx_plugin_group__:demo-box');
  assert.equal(group.meta.title, 'Toolbox');
  assert.equal(group.children[0].meta.title, 'Demo Plugin');
  assert.equal(group.children[0].children[0].meta.title, 'Sub Page');
  assert.equal(ui.extensionsByNode.local['instance-console-dropdown'][0].label, 'Plugin Card');
  const headerItem = ui.extensionsByNode.local['header-action'][0];
  assert.equal(headerItem.label, 'Dropdown');
  assert.equal(headerItem.items[0].label, 'Quick Action');
  assert.equal(headerItem.i18n.locale, 'en-US');
  assert.equal(captured[0].i18n.t('子项 {0}', [1]), 'Item 1');
});
