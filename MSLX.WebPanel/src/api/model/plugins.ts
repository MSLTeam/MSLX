import { t } from '@/i18n';

// 插件状态同时参与启停判断，保留接口原值，仅在展示时翻译。
export function pluginStatusLabel(status: string): string {
  switch (status) {
    case '已启用': return t('已启用');
    case '已禁用': return t('已禁用');
    case '加载失败': return t('加载失败');
    case '待删除': return t('待删除');
    case '待安装': return t('待安装');
    case '未加载': return t('未加载');
    default: return status || t('未知状态');
  }
}

export enum PluginMultiNodeSupport {
  NoTest = 'no-test', Supported = 'true', Unsupported = 'false',
}

export function parsePluginMultiNodeSupport(value: unknown): PluginMultiNodeSupport {
  if (value === undefined) return PluginMultiNodeSupport.NoTest;
  if (!Object.values(PluginMultiNodeSupport).includes(value as PluginMultiNodeSupport))
    throw new Error(t('插件多节点支持声明无效'));
  return value as PluginMultiNodeSupport;
}

export interface PluginListModel {
  id: string;
  name: string;
  description: string;
  icon: string;
  version: string;
  minSDKVersion: string;
  developer: string;
  authorUrl: string;
  pluginUrl: string;
  entryPath: string;
  status: string;
  supportsMultiNode?: PluginMultiNodeSupport;
  syncInfo?: any;
  hasPublicPages?: boolean;
  isPublicAccessEnabled?: boolean;
  categoryList?: PluginCategoryModel[];
}

export interface InstalPluginResponse {
  taskId: string;
}

export interface InstalPluginStatusModel {
  status: string;
  progress: number;
  message: string;
}

export interface PluginCategoryModel {
  id: number;
  name: string;
  sortOrder: number;
  createTime: string;
}

// 插件市场
export interface MarketPluginModel {
  appId: string;
  createdAt: string;
  developerAvatar: string;
  developerName: string;
  developerUid: number;
  icon: string;
  name: string;
  shortDesc: string;
  totalDownloads: number;
  categoryList?: PluginCategoryModel[];
}

export interface MarketPluginPageModel {
  size: number;
  total: number;
  page: number;
  list: MarketPluginModel[];
}

export interface MarketPluginVersionModel {
  id: number;
  changelog: string;
  createdAt: string;
  downloadCount: number;
  downloadLink: string;
  sha256: string;
  versionCode: number;
  versionName: string;
  minSdkVersion: string;
}

export interface MarketPluginVersionPageModel {
  size: number;
  total: number;
  page: number;
  list: MarketPluginVersionModel[];
}
