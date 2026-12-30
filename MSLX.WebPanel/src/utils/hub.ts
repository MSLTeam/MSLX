import { useUserStore } from '@/store';
import { languageHeaders, locale } from '@/i18n';
import { getPageNodeId, getNodeTarget, getNodeToken } from './nodeTarget';

export function getHubUrl(hubPath: string, targetNodeId?: string): string {
  const userStore = useUserStore();
  const { baseUrl, token } = userStore;

  const activeNodeId = targetNodeId ?? getPageNodeId();

  // 白名单 这些允许请求到子节点
  const slaveHubs = [
    '/api/hubs/frpLogsHub',
    '/api/hubs/updateProgressHub',
    '/api/hubs/creationProgressHub',
    '/api/hubs/instanceControlHub',
  ];

  const isSlaveRoute = targetNodeId !== undefined || slaveHubs.includes(hubPath) || slaveHubs.some(h => hubPath.startsWith(h));

  let finalBase = baseUrl || window.location.origin;

  if (activeNodeId !== 'local' && isSlaveRoute) {
    finalBase = getNodeTarget(activeNodeId).baseUrl;
  }

  // 拼接 URL 节点ID Token
  const hubUrl = new URL(hubPath, finalBase);
  // 浏览器的 WebSocket 握手不能自定义请求头。
  hubUrl.searchParams.set('lang', locale);
  if (token && (activeNodeId === 'local' || !isSlaveRoute)) {
    hubUrl.searchParams.append('x-user-token', token);
  }
  if (activeNodeId && activeNodeId !== 'local' && isSlaveRoute) {
    hubUrl.searchParams.append('x-node-id', activeNodeId);
  }

  return hubUrl.toString();
}

// SignalR 重连的时候调用这个（存在续订调用）
export function getHubOptions(hubUrl: string) {
  const nodeId = new URL(hubUrl).searchParams.get('x-node-id');
  return {
    withCredentials: false,
    headers: { ...languageHeaders },
    accessTokenFactory: nodeId ? () => getNodeToken(nodeId) : undefined,
  };
}
