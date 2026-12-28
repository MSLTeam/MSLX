<script setup lang="ts">
import { t } from '@/i18n';
import { ref, reactive, onMounted, onUnmounted, computed } from 'vue';
import { useRoute, useRouter } from 'vue-router';
import { MessagePlugin } from 'tdesign-vue-next';
import type { FormInstanceFunctions, FormRule } from 'tdesign-vue-next';
import { useUpdateStore, useUserStore } from '@/store';
import NotificationPlugin from 'tdesign-vue-next/es/notification/plugin';
import { request } from '@/utils/request';
import { passkeyLoginOptions, passkeyLoginVerify } from '@/api/accountSecurity';
import { getPasskey, passkeySupported, passkeyCancelled, signalUnknownPasskey } from '@/utils/passkey';

const userStore = useUserStore();
const updateStore = useUpdateStore();
const router = useRouter();
const route = useRoute();

// 定义 LocalStorage Key
const REMEMBER_URL = 'remembered_url';
const REMEMBER_USER = 'remembered_username';

// 状态控制
const loading = ref(false);
const requiresTwoFactor = ref(false);
let passkeyAbort: AbortController | undefined;
const hasPasskeys = ref(false);
const canPasskey = computed(() => !isChecking.value && isLocalBackend.value && hasPasskeys.value && passkeySupported());
const allowOAuth = ref(false);
const showPsw = ref(false);
const isLocalBackend = ref(false); // 是否是同源后端
const isChecking = ref(true); // 是否正在检测连接
const showForgetModal = ref(false); // 控制忘记密码弹窗

// 表单数据
const formData = reactive({
  url: localStorage.getItem(REMEMBER_URL) || '',
  username: localStorage.getItem(REMEMBER_USER) || '',
  password: '',
  twoFactorCode: '',
  checked: !!localStorage.getItem(REMEMBER_USER), // 记住用户名开关
});

const form = ref<FormInstanceFunctions>();

// 动态校验规则
const formRules = computed((): Record<string, FormRule[]> => {
  if (requiresTwoFactor.value)
    return { twoFactorCode: [{ required: true, message: t('请输入动态码或恢复码'), type: 'error' }] };
  const rules: Record<string, FormRule[]> = {
    username: [{ required: true, message: t('请输入用户名'), type: 'error' }],
    password: [{ required: true, message: t('请输入密码'), type: 'error' }],
  };
  // 只有非同源才校验 URL
  if (!isLocalBackend.value) {
    rules.url = [{ required: true, message: t('请输入服务器地址'), type: 'error' }];
  }
  return rules;
});

// 初始化检测：判断后端是否在本地
const initCheck = async () => {
  isChecking.value = true;
  // 检测同源
  const isLocal = await userStore.checkConnection(window.location.origin);

  if (isLocal) {
    isLocalBackend.value = true;
    formData.url = '';
  } else {
    isLocalBackend.value = false;
  }

  // 检查是否允许OAuth登录
  try {
    const res: any = await request.get({
      url: '/api/auth/oauth/status',
      baseURL: window.location.origin,
      headers: { 'X-MSLX-Public-Origin': window.location.origin },
    });
    hasPasskeys.value = res.allowPasskey === true;
    if (res.allowOAuth) {
      allowOAuth.value = true;
    }
    isChecking.value = false;
  } catch {
    isChecking.value = false;
  }
};

// 提交登录
const onSubmit = async ({ validateResult }) => {
  if (validateResult === true) {
    loading.value = true;
    try {
      const result = await userStore.login({
        url: isLocalBackend.value ? '' : formData.url, // 同源传空，异地传值
        // url: isLocalBackend.value ? window.location.origin : formData.url, // 同源传空，异地传值
        username: formData.username,
        password: formData.password,
        twoFactorCode: formData.twoFactorCode || undefined,
        checked: formData.checked,
      });

      if (result.requiresTwoFactor) {
        requiresTwoFactor.value = true;
        return;
      }
      finishLogin();
    } catch (e: any) {
      MessagePlugin.error(e.message || t('登录失败，请检查账号密码'));
    } finally {
      loading.value = false;
    }
  }
};

const cancelTwoFactor = () => {
  requiresTwoFactor.value = false;
  formData.password = '';
  formData.twoFactorCode = '';
};
const finishLogin = () => {
  MessagePlugin.success(t('登录成功'));

  // 跳转逻辑
  const redirect = route.query.redirect as string;
  const redirectUrl = redirect ? decodeURIComponent(redirect) : '/dashboard/base';
  router.push(redirectUrl);

  NotificationPlugin.success({
    content: t('欢迎回来！{0}', [userStore.userInfo.name]),
    title: t('MSLX 控制台'),
    closeBtn: true,
  });

  // 检查更新
  updateStore.checkAppUpdate(false);
};
const handlePasskey = async () => {
  if (!canPasskey.value) return;
  loading.value = true;
  passkeyAbort?.abort();
  passkeyAbort = new AbortController();
  try {
    const { challengeId, options } = await passkeyLoginOptions();
    const credential = await getPasskey(options, passkeyAbort.signal);
    let result;
    try {
      result = await passkeyLoginVerify({ challengeId, credential });
    } catch (error) {
      await signalUnknownPasskey(credential, error);
      throw error;
    }
    await userStore.completeLogin(result.token, '');
    finishLogin();
  } catch (error: any) {
    if (!passkeyCancelled(error)) MessagePlugin.error(error.message || t('通行密钥登录失败'));
  } finally {
    loading.value = false;
  }
};
onUnmounted(() => {
  // 表单离开后再清理，避免登录成功时清空密码触发必填提示。
  cancelTwoFactor();
  passkeyAbort?.abort();
});

// MSL登录
const handleMSLLogin = async () => {
  try {
    loading.value = true;

    // state
    const state = Math.random().toString(36).substring(2, 15) + Math.random().toString(36).substring(2, 15);
    localStorage.setItem('oauth_state', state);

    const callbackUrl = `${window.location.origin}/oauth/callback?mode=login`;

    // 请求后端获取 OAuth 跳转链接
    const res: any = await request.get({
      url: '/api/auth/oauth/url',
      params: {
        state: state,
        callback: callbackUrl,
      },
    });

    if (res && res.url) {
      window.location.href = res.url;
    } else {
      throw new Error(res.message || t('获取授权地址失败'));
    }
  } catch (e: any) {
    MessagePlugin.error(e.message || t('无法连接到认证服务器'));
    loading.value = false;
  }
};

onMounted(() => {
  initCheck();
});
</script>

<template>
  <div>
    <t-form
      :key="requiresTwoFactor ? 'two-factor' : 'password'"
      :id="requiresTwoFactor ? 'totp-login-form' : 'password-login-form'"
      ref="form"
      class="login-form"
      :class="{ 'two-factor-form': requiresTwoFactor }"
      :data="formData"
      :rules="formRules"
      label-width="0"
      @submit="onSubmit"
    >
      <div v-if="isChecking" class="loading-wrapper">
        <t-loading :text="$t('正在连接服务...')" size="small" />
      </div>

      <div v-else-if="!requiresTwoFactor" class="input-group">
        <t-form-item v-if="!isLocalBackend" name="url">
          <t-input v-model="formData.url" size="large" :placeholder="$t('服务器地址 (如 localhost:1027)')" class="glass-input">
            <template #prefix-icon><t-icon name="server" /></template>
          </t-input>
        </t-form-item>

        <t-form-item name="username">
          <t-input
            v-model="formData.username"
            name="username"
            autocomplete="username"
            :spellcheck="false"
            autocapitalize="none"
            size="large"
            :placeholder="$t('请输入用户名')"
            class="glass-input"
          >
            <template #prefix-icon><t-icon name="user" /></template>
          </t-input>
        </t-form-item>

        <t-form-item name="password">
          <t-input
            v-model="formData.password"
            name="password"
            size="large"
            :type="showPsw ? 'text' : 'password'"
            :placeholder="$t('请输入密码')"
            class="glass-input"
            autocomplete="current-password"
          >
            <template #prefix-icon><t-icon name="lock-on" /></template>
            <template #suffix-icon>
              <t-icon :name="showPsw ? 'browse' : 'browse-off'" style="cursor: pointer" @click="showPsw = !showPsw" />
            </template>
          </t-input>
        </t-form-item>
      </div>

      <div v-else class="input-group">
        <p>{{ $t('密码已验证，请输入验证器的动态码或一次性恢复码。') }}</p>
        <t-form-item name="twoFactorCode">
          <t-input
            v-model="formData.twoFactorCode"
            name="one-time-code"
            type="text"
            :spellcheck="false"
            autocapitalize="none"
            enterkeyhint="done"
            autofocus
            autocomplete="one-time-code"
            :maxlength="64"
            size="large"
            :placeholder="$t('动态码或恢复码')"
          />
        </t-form-item>
      </div>

      <div v-if="!requiresTwoFactor" class="check-container">
        <t-checkbox v-model="formData.checked">{{ $t('记住用户名') }}</t-checkbox>
        <t-link theme="primary" hover="color" @click="showForgetModal = true"> {{ $t('忘记密码？') }} </t-link>
      </div>

      <t-form-item class="btn-container">
        <div class="btn-wrapper">
          <t-button block size="large" type="submit" class="login-btn" :loading="loading">{{
            requiresTwoFactor ? $t('验 证') : $t('登 录')
          }}</t-button>

          <div v-if="requiresTwoFactor" class="alternative-login two-factor-return">
            <button type="button" class="msl-link-btn" :disabled="loading" @click="cancelTwoFactor">
              <t-icon name="rollback" /><span>{{ $t('返回密码登录') }}</span>
            </button>
          </div>
          <div v-else-if="canPasskey || allowOAuth" class="alternative-login">
            <button v-if="canPasskey" type="button" class="msl-link-btn" :disabled="loading" @click="handlePasskey">
              <t-icon name="secured" /><span>{{ $t('使用通行密钥登录') }}</span>
            </button>
            <button v-if="allowOAuth" type="button" class="msl-link-btn" :disabled="loading" @click="handleMSLLogin">
              <t-icon name="user-transmit" /><span>{{ $t('使用 MSL 账户登录') }}</span>
            </button>
          </div>
        </div>
      </t-form-item>
    </t-form>
    <t-dialog v-model:visible="showForgetModal" :header="$t('找回或重置密码')" :footer="false" width="480px" attach="body">
      <div class="reset-guide">
        <div class="guide-item">
          <div class="guide-title"><t-icon name="user-talk" /> {{ $t('方式一：联系管理员') }}</div>
          <p class="guide-desc">{{ $t('如果系统中存在其他管理员账号，请联系对应人员协助您在后台重置密码。') }}</p>
        </div>

        <t-divider dashed style="margin: 16px 0" />

        <div class="guide-item">
          <div class="guide-title"><t-icon name="refresh" /> {{ $t('方式二：初始化默认账户') }}</div>
          <p class="guide-desc">{{ $t('若无法联系其他管理员，请先停止MSLX，然后在软件数据文件夹删除以下文件：') }}</p>
          <div class="code-block">DaemonData/Configs/UserList.json</div>
          <p>
            <t-alert style="margin-top: 10px"
              >{{ $t('操作提示：删除该文件后，请') }}<strong>{{ $t('重启MSLX') }}</strong>{{ $t('。系统将自动重新创建包含默认账号密码信息的文件在软件数据目录。') }}</t-alert
            >
          </p>
        </div>
      </div>
    </t-dialog>
  </div>
</template>

<style lang="less" scoped>
.login-form {
  .loading-wrapper {
    display: flex;
    justify-content: center;
    padding: 20px 0;
  }

  .input-group {
    display: flex;
    flex-direction: column;
    gap: 16px;
  }

  // 输入框样式
  :deep(.t-input) {
    border-radius: 8px;
    box-shadow: none;
    transition: all 0.3s;
    background-color: rgba(255, 255, 255, 0.6); // 微透明背景

    &:hover,
    &:focus-within {
      background-color: rgba(255, 255, 255, 0.95);
    }
  }

  .check-container {
    display: flex;
    justify-content: space-between;
    align-items: center;
    margin: 16px 0 24px;
  }

  .login-btn {
    border-radius: 24px;
    font-weight: bold;
    height: 48px;
    font-size: 16px;
    background-color: #fff;
    color: #333;
    border: none;
    transition: transform 0.2s;

    &:hover {
      background-color: #f2f2f2;
      transform: scale(1.02);
    }
  }

  &.two-factor-form .btn-container {
    margin-top: 24px;
  }

  .btn-wrapper > .t-button {
    margin-left: 0;
  }

  .btn-container {
    // 让表单项内容区域占满宽度
    :deep(.t-form__content) {
      width: 100%;
    }
  }

  // 包裹容器样式
  .btn-wrapper {
    width: 100%;
    display: flex;
    flex-direction: column; // 强制垂直排列
  }

  .alternative-login {
    margin-top: 20px;
    display: flex;
    justify-content: center;
    align-items: center;
    flex-wrap: nowrap;
    column-gap: 12px;
  }

  .two-factor-return {
    margin-top: 16px;
  }

  .msl-link-btn {
    appearance: none;
    border: 0;
    background: transparent;
    font-family: inherit;
    line-height: 1.5;
    position: relative;
    display: inline-flex;
    align-items: center;
    justify-content: center;
    font-size: 14px;
    white-space: nowrap;
    color: var(--td-text-color-secondary);
    cursor: pointer;
    padding: 4px 0;
    transition: all 0.3s cubic-bezier(0.4, 0, 0.2, 1);

    // 图标样式
    :deep(.t-icon) {
      font-size: 16px;
      margin-right: 6px;
      transition: transform 0.3s;
    }

    // 伪元素下划线
    &::after {
      content: '';
      position: absolute;
      bottom: 0;
      left: 50%;
      width: 0;
      height: 2px;
      background-color: var(--td-brand-color);
      transition: all 0.3s ease-in-out;
      transform: translateX(-50%);
      opacity: 0;
    }

    // 悬浮状态
    &:focus-visible {
      outline: 2px solid var(--td-brand-color);
      outline-offset: 4px;
      border-radius: 2px;
    }
    &:disabled {
      opacity: 0.5;
      cursor: wait;
    }

    &:hover:not(:disabled) {
      color: var(--td-brand-color);

      // 图标轻微上浮
      :deep(.t-icon) {
        transform: translateY(-1px);
      }

      // 下划线展开
      &::after {
        width: 100%;
        opacity: 1;
      }
    }

    // 点击时
    &:active {
      opacity: 0.8;
      transform: scale(0.98);
    }
  }
}

@media (max-width: 360px) {
  .login-form {
    .alternative-login {
      column-gap: 8px;
    }
    .msl-link-btn {
      font-size: 12px;
      :deep(.t-icon) {
        font-size: 14px;
        margin-right: 4px;
      }
    }
  }
}

// 适配亮色主题
:global(.light) .login-btn {
  background-color: var(--td-brand-color);
  color: #fff;
}

// 重置密码弹窗
.reset-guide {
  padding: 8px 4px;

  .guide-item {
    .guide-title {
      font-weight: 600;
      font-size: 15px;
      color: var(--td-text-color-primary);
      display: flex;
      align-items: center;
      gap: 8px;
      margin-bottom: 8px;
    }

    .guide-desc {
      font-size: 13px;
      color: var(--td-text-color-secondary);
      line-height: 1.6;
      margin-bottom: 8px;
    }

    .code-block {
      background-color: var(--td-bg-color-secondarycontainer);
      padding: 8px 12px;
      border-radius: 6px;
      font-family: monospace;
      color: var(--td-brand-color);
      font-size: 13px;
      word-break: break-all;
      border: 1px dashed var(--td-component-border);
    }
  }
}
</style>
