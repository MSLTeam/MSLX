import { t } from '@/i18n';
import { defineComponent, h, inject, onBeforeUnmount, onErrorCaptured, provide, shallowRef } from 'vue';
import * as signalR from '@microsoft/signalr';
import { request } from '@/utils/request';
import { BASE_URL_NAME, TOKEN_NAME } from '@/config/global';
import { getPageNodeId, getNodeTarget, nodeResourceUrl, getPluginPublicUrl } from './nodeTarget';
import { getMediaToken, getDownloadToken } from './scopedToken';
import { getHubUrl, getHubOptions } from './hub';
import { createPluginI18n, providePluginI18n, type PluginI18nInstance } from './pluginI18n';

const contextKey = Symbol.for('MSLX.PluginNodeContext');
const account = () => `${localStorage.getItem(BASE_URL_NAME)}:${localStorage.getItem(TOKEN_NAME)}`;

export function createPluginNodeContext(nodeId = getPageNodeId(), pluginId = '', i18n?: PluginI18nInstance) {
  const owner = account();
  const abort = new AbortController();
  const hubs = new Set<signalR.HubConnection>();
  const pluginI18n = i18n ?? createPluginI18n();
  let disposed = false;
  const assertActive = () => {
    if (disposed || owner !== account()) throw new Error(t('插件页面或登录状态已变化，请重新操作'));
    getNodeTarget(nodeId);
  };
  const send = (config: any, options: any = {}) => {
    assertActive();
    if (/^(?:[a-z][a-z0-9+.-]*:|\/\/)/i.test(config.url || '')) throw new Error(t('节点上下文请求请使用相对 API 地址'));
    return request.request({ ...config, signal: config.signal || abort.signal }, {
      ...options,
      targetNodeId: options.targetNodeId || config.headers?.['x-node-id'] || (options.requestToSlaveNode === false ? 'local' : nodeId),
    });
  };
  const client = {
    request: send,
    get: (config: any, options?: any) => send({ ...config, method: 'GET' }, options),
    post: (config: any, options?: any) => send({ ...config, method: 'POST' }, options),
    put: (config: any, options?: any) => send({ ...config, method: 'PUT' }, options),
    patch: (config: any, options?: any) => send({ ...config, method: 'PATCH' }, options),
    delete: (config: any, options?: any) => send({ ...config, method: 'DELETE' }, options),
  };
  return Object.freeze({
    nodeId, pluginId, i18n: pluginI18n, request: client,
    getTarget: () => { assertActive(); return getNodeTarget(nodeId); },
    publicPageUrl: (path: string, options?: { absolute?: boolean }) => getPluginPublicUrl(path, nodeId, options),
    async resourceUrl(path: string, scope: 'media' | 'download' = 'media') {
      assertActive();
      const token = await (scope === 'media' ? getMediaToken(nodeId) : getDownloadToken(nodeId));
      assertActive();
      return nodeResourceUrl(path, token, scope === 'media' ? 'media_token' : 'download_token').toString();
    },
    createHub(path: string) {
      assertActive();
      const url = getHubUrl(path, nodeId);
      const options = getHubOptions(url);
      const factory = options.accessTokenFactory;
      const hub = new signalR.HubConnectionBuilder().withUrl(url, {
        ...options, ...(factory ? { accessTokenFactory: () => { assertActive(); return factory(); } } : {}),
      }).withAutomaticReconnect().build();
      hubs.add(hub);
      return hub;
    },
    dispose() {
      disposed = true; abort.abort();
      for (const hub of hubs) void hub.stop();
      hubs.clear();
    },
  });
}

export function usePluginNodeContext() {
  const supplied = inject<ReturnType<typeof createPluginNodeContext> | null>(contextKey, null);
  if (!supplied) throw new Error(t('请在宿主插件组件内使用节点上下文'));
  return supplied;
}

// Keep attrs, slots, events and exposed methods intact for all nine extension slots.
export function bindPluginComponent(component: any, nodeId: string, pluginId: string, i18n?: PluginI18nInstance) {
  return defineComponent({
    name: 'NodeBoundPlugin', inheritAttrs: false,
    setup(_props, { attrs, slots, expose }) {
      const child = shallowRef<any>();
      const failed = shallowRef(false);
      const pluginI18n = i18n ?? createPluginI18n();
      const context = createPluginNodeContext(nodeId, pluginId, pluginI18n);
      providePluginI18n(pluginI18n);
      provide(contextKey, context);
      onBeforeUnmount(() => context.dispose());
      onErrorCaptured(error => {
        console.error(`[MSLX Plugin] 插件组件渲染失败 (${pluginId}):`, error);
        failed.value = true;
        return false;
      });
      expose(new Proxy({}, {
        has: (target, key) => Reflect.has(target, key) || !!child.value && key in child.value,
        get: (target, key) => {
          if (Reflect.has(target, key)) return Reflect.get(target, key);
          const value = child.value?.[key];
          return typeof value === 'function' ? value.bind(child.value) : value;
        },
      }));
      return () => failed.value ? null : h(component, { ...attrs, ref: child }, slots);
    },
  });
}
