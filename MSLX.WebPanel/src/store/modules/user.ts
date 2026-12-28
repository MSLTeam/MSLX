import { t } from '@/i18n';
import { defineStore } from 'pinia';
import { TOKEN_NAME, BASE_URL_NAME } from '@/config/global';
import { store, usePermissionStore, useNodeStore } from '@/store';
import { request } from '@/utils/request';
import { changeUrl } from '@/router';
import { clearMediaToken, getMediaToken, getSyncMediaToken, getDownloadToken, getSyncDownloadToken } from '@/utils/scopedToken';

// 存储记忆信息
const REMEMBER_URL_NAME = 'remembered_url';
const REMEMBER_USER_NAME = 'remembered_username';

const InitUserInfo = {
  name: '',
  username: '',
  avatar: '',
  id: '',
  version: '',
  systemInfo:{
    netVersion: "",
    osType: "",
    osVersion: "",
    osArchitecture: "",
    hostname: "",
    docker: false,
  },
  targetFrontendVersion:{
    desktop:"",
    panel: ""
  },
  roles: [],
};

export const useUserStore = defineStore('user', {
  state: () => ({
    token: localStorage.getItem(TOKEN_NAME) || '',
    baseUrl: localStorage.getItem(BASE_URL_NAME) || window.location.origin,
    userInfo: { ...InitUserInfo },
  }),

  getters: {
    roles: (state) => state.userInfo?.roles || [],
    isAdmin: (state) => state.userInfo?.roles?.includes('all') || false,
  },

  actions: {
    // 判断后端是否同源
    async checkConnection(baseUrl: string) {
      let processedUrl = baseUrl;
      if (baseUrl && !/^(https?:)?\/\//.test(baseUrl)) {
        processedUrl = `http://${baseUrl}`;
      }
      try {
        await request.get({
          url: '/api/ping',
          baseURL: processedUrl || undefined,
          timeout: 3000,
        });
        return true;
      } catch {
        return false;
      }
    },

    // 登录
    async login(loginParams: Record<string, unknown>) {
      const { url, username, password, checked, twoFactorCode } = loginParams;

      // 处理 URL
      let processedUrl = url as string;
      if (processedUrl && !/^(https?:)?\/\//.test(processedUrl)) {
        processedUrl = `http://${processedUrl}`;
      }
      const requestBaseUrl = processedUrl || '';

      try {
        // 二步验证完成前不修改登录状态。
        const res = await request.post({
          url: '/api/auth/login',
          baseURL: requestBaseUrl,
          data: { username, password, twoFactorCode },
        });

        if (res.requiresTwoFactor) return { requiresTwoFactor: true };
        await this.completeLogin(res.token, requestBaseUrl);

        // 处理记住账号
        if (checked) {
          localStorage.setItem(REMEMBER_URL_NAME, (url as string) || '');
          localStorage.setItem(REMEMBER_USER_NAME, username as string);
        } else {
          localStorage.removeItem(REMEMBER_URL_NAME);
          localStorage.removeItem(REMEMBER_USER_NAME);
        }

        return { requiresTwoFactor: false };

      } catch (e) {
        console.error('Login failed:', e);
        throw e;
      }
    },

    setSessionToken(token: string) {
      if (!token) throw new Error(t('服务端未返回登录凭据'));
      clearMediaToken();
      this.token = token;
      localStorage.setItem(TOKEN_NAME, token);
    },

    async completeLogin(token: string, baseUrl = '') {
      this.setSessionToken(token);
      this.baseUrl = baseUrl;
      localStorage.setItem(BASE_URL_NAME, baseUrl);
      localStorage.removeItem('ACTIVE_NODE_ID');
      localStorage.removeItem('ACTIVE_NODE_URL');
      await this.getUserInfo();
      if (!this.token) throw new Error(t('无法初始化登录状态'));
    },

    // oauth 登录
    async loginByOAuth(data: { token: string; userInfo?: any }) {
      try {
        clearMediaToken();
        this.token = data.token;
        localStorage.setItem(TOKEN_NAME, data.token);

        if (!this.baseUrl) {
          this.baseUrl = window.location.origin;
          localStorage.setItem(BASE_URL_NAME, this.baseUrl);
        }

        await this.getUserInfo();

      } catch (e) {
        console.error('OAuth登录失败:', e);
        throw e;
      }
    },


    // 用户信息
    async getUserInfo() {
      if (!this.token) return;

      try {
        const resData = await request.get({
          url: '/api/status',
        }, {
          requestToSlaveNode: false
        });

        // 存储用户信息
        this.userInfo = {
          ...InitUserInfo,
          ...resData,
          name: resData.user || resData.username, // 兼容字段
          roles: resData.roles || [],
        };

        // 初始化路由权限
        const permissionStore = usePermissionStore();
        await permissionStore.initRoutes(this.userInfo.roles);

        // 预热媒体凭据
        getMediaToken().catch(() => {});

      } catch (e) {
        console.error('Get user info failed:', e);
        await this.logout();
        changeUrl('/login');
      }
    },

    // 登出
    async logout() {
      if (this.token) {
        try {
          await request.post({ url: '/api/user/logout' });
        } catch (e) {
          console.error('Backend logout failed:', e);
        }
      }

      clearMediaToken();

      const permissionStore = usePermissionStore();
      await permissionStore.clearRoutes();

      localStorage.removeItem(TOKEN_NAME);
      localStorage.removeItem(BASE_URL_NAME);
      localStorage.removeItem('ACTIVE_NODE_ID');
      localStorage.removeItem('ACTIVE_NODE_URL');
      this.token = '';
      this.baseUrl = '';
      this.userInfo = { ...InitUserInfo };
      useNodeStore().navigationNodeId = 'local';
      (await import('@/utils/pluginManager')).resetPluginRuntime();
    },

    async removeToken() {
      clearMediaToken();
      this.token = '';
    },

    // 媒体与下载专用降权凭据 (Scoped Tokens)
    async getMediaToken(): Promise<string> {
      return await getMediaToken();
    },

    getSyncMediaToken(): string {
      return getSyncMediaToken();
    },

    getMediaTokenParam(): string {
      const mediaToken = getSyncMediaToken();
      if (mediaToken) {
        return `?media_token=${encodeURIComponent(mediaToken)}`;
      }
      return this.token ? `?x-user-token=${encodeURIComponent(this.token)}` : '';
    },

    async getDownloadToken(): Promise<string> {
      return await getDownloadToken();
    },

    getSyncDownloadToken(): string {
      return getSyncDownloadToken();
    },
  },

  persist: {
    afterRestore: (ctx) => {
      if (ctx.store.token) {
        // 页面刷新后，利用 Token 重新拉取 Status 信息
        ctx.store.getUserInfo();
      }
    },
  },
});

export function getUserStore() {
  return useUserStore(store);
}
