<script setup lang="ts">
import { locale, t } from '@/i18n';
import { reactive, ref, watch } from 'vue';
import { MessagePlugin, DialogPlugin } from 'tdesign-vue-next';
import {
  RefreshIcon,
  LockOnIcon,
  CheckCircleIcon,
  TimeIcon,
  UserIcon,
  ImageIcon,
  LogoQqIcon,
  LinkIcon,
  DocumentLocationIcon,
} from 'tdesign-icons-vue-next';

import { getSelfInfo, updateSelfInfo } from '@/api/user';
import type { UserInfoModel, UpdateUserRequest } from '@/api/model/user';
import { useUserStore } from '@/store';
import { request } from '@/utils/request';
import { isInternalNetwork } from '@/utils/tools';
import { changeUrl } from '@/router';

const emit = defineEmits<{ loaded: [info: UserInfoModel] }>();
const userStore = useUserStore();

const loading = ref(false);
const submitLoading = ref(false);
const showApiKey = ref(false);
const originalUsername = ref('');
const qqNumber = ref('');
const avatarMode = ref<'qq' | 'custom'>('qq');

const userInfo = reactive<UserInfoModel>({
  id: '',
  username: '',
  name: '',
  avatar: '',
  role: '',
  apiKey: '',
  lastLoginTime: '',
  openMSLID: '',
});

const securityState = reactive({
  changePassword: false,
  oldPassword: '',
  newPassword: '',
  confirmPassword: '',
});

// 初始化数据方法，供父组件调用
const initData = async () => {
  loading.value = true;
  try {
    const userData = await getSelfInfo();
    Object.assign(userInfo, userData);
    emit('loaded', userData);
    originalUsername.value = userData.username;

    // 解析头像模式
    const qqMatch = userData.avatar && userData.avatar.match(/nk=(\d+)/);
    if (qqMatch && qqMatch[1]) {
      avatarMode.value = 'qq';
      qqNumber.value = qqMatch[1];
    } else {
      avatarMode.value = 'custom';
    }
  } catch (e: any) {
    MessagePlugin.error(e.message || t('用户加载失败'));
  } finally {
    loading.value = false;
  }
};

// 监听 QQ 号变化
watch(qqNumber, (val) => {
  if (avatarMode.value === 'qq' && val) {
    userInfo.avatar = `https://q.qlogo.cn/g?b=qq&nk=${val}&s=640`;
  }
});

const handleModeChange = (val: any) => {
  if (val === 'qq' && qqNumber.value) {
    userInfo.avatar = `https://q.qlogo.cn/g?b=qq&nk=${qqNumber.value}&s=640`;
  }
};

const copyApiKey = () => {
  if (!userInfo.apiKey) return;
  navigator.clipboard.writeText(userInfo.apiKey).then(() => {
    MessagePlugin.success(t('API Key 已复制'));
  });
};

const resetApiKey = () => {
  const confirmDia = DialogPlugin.confirm({
    header: t('重置 API 密钥'),
    theme: 'warning',
    body: t('重置后，所有使用旧 Key 的外部工具将立即失效，确定要继续吗？'),
    onConfirm: async () => {
      try {
        confirmDia.hide();
        await updateSelfInfo({ resetApiKey: true });
        MessagePlugin.success(t('API Key 重置成功'));
        const newData = await getSelfInfo();
        userInfo.apiKey = newData.apiKey;
      } catch (e: any) {
        MessagePlugin.error(e.message || t('重置失败'));
      }
    },
  });
};

const onUserSubmit = async () => {
  if (userInfo.id === 'system-admin') {
    MessagePlugin.warning(t('系统级APIKey账户无法修改用户信息'));
    return;
  }
  if (securityState.changePassword) {
    if (!securityState.oldPassword) {
      MessagePlugin.warning(t('请输入旧密码'));
      return;
    }
    if (!securityState.newPassword) {
      MessagePlugin.warning(t('请输入新密码'));
      return;
    }
    if (securityState.newPassword !== securityState.confirmPassword) {
      MessagePlugin.error(t('两次输入的密码不一致'));
      return;
    }
  }

  const isUsernameChanged = userInfo.username !== originalUsername.value;
  const isPasswordChanged = securityState.changePassword && !!securityState.newPassword;

  submitLoading.value = true;
  try {
    const updateData: UpdateUserRequest = {
      username: userInfo.username,
      name: userInfo.name,
      avatar: userInfo.avatar,
      oldPassword: isPasswordChanged ? securityState.oldPassword : undefined,
      password: isPasswordChanged ? securityState.newPassword : undefined,
      resetApiKey: false,
    };

    await updateSelfInfo(updateData);

    securityState.changePassword = false;
    securityState.oldPassword = '';
    securityState.newPassword = '';
    securityState.confirmPassword = '';
    originalUsername.value = userInfo.username;

    MessagePlugin.success(t('个人信息保存成功'));

    if (isUsernameChanged || isPasswordChanged) {
      DialogPlugin.alert({
        header: t('重新登录'),
        body: t('账号或密码已变更，请重新登录以生效。'),
        confirmBtn: t('去登录'),
        onConfirm: async () => {
          await userStore.logout();
          window.location.reload();
        },
      });
    } else {
      await userStore.getUserInfo();
    }
  } catch (error: any) {
    MessagePlugin.error(error.message);
  } finally {
    submitLoading.value = false;
  }
};

defineExpose({ initData });

// 绑定/解绑MSL账户
const bindLoading = ref(false); // 绑定按钮 loading 状态

const handleBindMSL = async () => {
  bindLoading.value = true;
  try {
    const state = Math.random().toString(36).substring(2, 15) + Math.random().toString(36).substring(2, 15);
    localStorage.setItem('oauth_state', state);
    const callbackUrl = `${window.location.origin}/oauth/callback?mode=bind`;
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
      MessagePlugin.error(res.message || t('获取绑定地址失败'));
      bindLoading.value = false;
    }
  } catch (e: any) {
    MessagePlugin.error(e.message || t('请求失败'));
    bindLoading.value = false;
  }
};

const handleUnbindMSL = () => {
  const confirmDia = DialogPlugin.confirm({
    header: t('解除绑定'),
    theme: 'warning',
    body: t('确定要解除与 MSL 账户的绑定吗？解绑后您将无法使用 MSL 账户快捷登录。'),
    onConfirm: async () => {
      try {
        confirmDia.hide();
        await request.post({
          url: '/api/auth/oauth/unbind',
        });
        MessagePlugin.success(t('解绑成功'));
        await initData();
      } catch (e: any) {
        MessagePlugin.error(e.message || t('解绑失败'));
      }
    },
  });
};

// 头像特效状态
const isAvatarAnimating = ref(false);
const handleAvatarClick = () => {
  if (isAvatarAnimating.value) return; // 别一直点啊～
  isAvatarAnimating.value = true;
  setTimeout(() => {
    isAvatarAnimating.value = false;
  }, 600);
};
</script>

<template>
  <div
    :aria-disabled="userInfo.id === 'system-admin'"
    class="design-card list-item-anim relative flex flex-col bg-[var(--td-bg-color-container)]/80 rounded-2xl border border-[var(--td-component-border)] shadow-sm transition-all duration-300 aria-disabled:opacity-50 aria-disabled:cursor-not-allowed aria-disabled:pointer-events-none"
  >
    <t-loading :loading="loading" show-overlay>
      <div
        class="flex flex-col sm:flex-row items-center sm:items-start gap-6 p-6 sm:p-8 pb-8 border-b border-dashed border-zinc-200/70 dark:border-zinc-700/60 relative overflow-hidden"
      >
        <div
          class="absolute -top-10 -right-10 w-40 h-40 bg-[var(--color-primary)]/5 rounded-full blur-3xl pointer-events-none"
        ></div>

        <div class="relative shrink-0 group cursor-pointer" @click="handleAvatarClick">
          <div
            class="absolute inset-0 rounded-full z-0 pointer-events-none transition-opacity"
            :class="isAvatarAnimating ? 'animate-magic-burst' : 'opacity-0'"
            style="background: radial-gradient(circle, var(--color-primary-light) 0%, transparent 70%)"
          ></div>

          <t-avatar
            :image="userInfo.avatar"
            size="84px"
            shape="circle"
            class="ring-4 ring-white dark:ring-zinc-800 shadow-lg !bg-[var(--color-primary)]/10 !text-[var(--color-primary)] z-10 transition-all duration-300 relative"
            :class="[
              isAvatarAnimating
                ? 'animate-jelly-pop'
                : 'group-hover:scale-105 group-hover:-rotate-6 group-hover:shadow-xl group-hover:shadow-[var(--color-primary)]/20',
            ]"
          >
            <span class="font-extrabold text-3xl">{{
              userInfo.name ? userInfo.name.slice(0, 1).toUpperCase() : 'U'
            }}</span>
          </t-avatar>
        </div>

        <div class="flex flex-col items-center sm:items-start gap-2.5 pt-1 z-10 w-full">
          <div class="flex flex-col sm:flex-row items-center gap-3">
            <h1
              v-if="userInfo.id !== 'system-admin'"
              class="text-2xl font-extrabold tracking-tight text-[var(--td-text-color-primary)] m-0 leading-none"
            >
              {{ userInfo.name || $t('未设置昵称') }}
            </h1>

            <h1
              v-if="userInfo.id === 'system-admin'"
              class="text-2xl font-extrabold tracking-tight text-[var(--td-text-color-primary)] m-0 leading-none"
            >
              {{ $t('{0} (全局管理员APIKey账户)', [userInfo.name || $t('未设置昵称')]) }}
            </h1>
            <span
              v-if="userInfo.role === 'admin'"
              class="inline-flex items-center px-2.5 py-1 rounded-md bg-[var(--color-success)]/10 text-[var(--color-success)] font-extrabold text-[11px] tracking-wider uppercase border border-[var(--color-success)]/20 shadow-sm"
            >
              {{ $t('管理员') }}
            </span>
            <span
              v-else
              class="inline-flex items-center px-2.5 py-1 rounded-md bg-[var(--color-primary)]/10 text-[var(--color-primary)] font-extrabold text-[11px] tracking-wider uppercase border border-[var(--color-primary)]/20 shadow-sm"
            >
              {{ $t('普通用户') }}
            </span>
          </div>

          <div class="flex flex-col sm:flex-row items-center gap-2 sm:gap-4 text-sm mt-1">
            <div
              class="flex items-center gap-1.5 px-2.5 py-1 rounded-lg bg-zinc-100/80 dark:bg-zinc-900/50 border border-[var(--td-component-border)] text-[var(--td-text-color-secondary)] font-mono font-medium shadow-inner"
            >
              <span class="text-[var(--td-text-color-secondary)] font-bold">@</span>{{ userInfo.username }}
            </div>

            <div
              v-if="userInfo.lastLoginTime"
              class="flex items-center gap-1.5 text-xs text-[var(--td-text-color-secondary)] font-medium"
            >
              <time-icon class="opacity-70 text-[var(--color-primary)]" size="14px" />
              {{ $t('上次登录:') }} <span class="font-mono">{{ new Date(userInfo.lastLoginTime).toLocaleString(locale) }}</span>
            </div>
          </div>
        </div>
      </div>

      <div class="p-5 sm:p-6 sm:px-8 pt-6">
        <t-form ref="userForm" :data="userInfo" :label-width="120" label-align="left" @submit="onUserSubmit">
          <t-form-item :label="$t('头像设置')">
            <div class="flex flex-col items-start gap-3 w-full">
              <t-radio-group v-model="avatarMode" variant="default-filled" @change="handleModeChange">
                <t-radio-button value="qq"><logo-qq-icon class="opacity-80" /> {{ $t('QQ头像') }}</t-radio-button>
                <t-radio-button value="custom"><link-icon class="opacity-80" /> {{ $t('链接') }}</t-radio-button>
              </t-radio-group>

              <div class="w-full">
                <t-input
                  v-if="avatarMode === 'qq'"
                  v-model="qqNumber"
                  :placeholder="$t('输入 QQ 号自动获取头像')"
                  type="number"
                >
                  <template #prefix-icon><user-icon class="opacity-60 text-zinc-400" /></template>
                </t-input>
                <t-input v-else v-model="userInfo.avatar" :placeholder="$t('请输入图片 URL 链接')">
                  <template #prefix-icon><image-icon class="opacity-60 text-zinc-400" /></template>
                </t-input>
              </div>
            </div>
          </t-form-item>

          <t-form-item :label="$t('用户昵称')" name="name">
            <t-input v-model="userInfo.name" :placeholder="$t('设置前台显示的名称')" />
          </t-form-item>

          <t-form-item :label="$t('登录账号')" name="username">
            <t-input v-model="userInfo.username" :placeholder="$t('登录唯一标识')" />
          </t-form-item>

          <t-form-item label="API Key">
            <template #help>
              <span class="text-[11px] font-medium text-[var(--td-text-color-secondary)] mt-1 inline-block"
                >{{ $t('用于 MSLX 桌面版或第三方工具连接的凭证，请妥善保管。API文档请点击上方蓝色图标前往查看。') }}</span
              >
            </template>
            <t-input
              :value="userInfo.apiKey"
              :type="showApiKey ? 'text' : 'password'"
              readonly
              :placeholder="$t('点击重置生成全新 Key')"
              class="!font-mono !bg-zinc-50/50 dark:!bg-zinc-900/30"
            >
              <template #suffix>
                <div class="flex items-center gap-1">
                  <t-button
                    variant="text"
                    size="small"
                    class="hover:!bg-[var(--color-primary)]/10 hover:!text-[var(--color-primary)] !h-auto !w-auto !p-1.5 !rounded-md"
                    :title="$t('复制')"
                    @click="copyApiKey"
                  >
                    <t-icon name="file-copy" />
                  </t-button>
                  <t-button
                    variant="text"
                    theme="primary"
                    size="small"
                    class="hover:!bg-[var(--color-primary)]/10 hover:!text-[var(--color-primary)] !h-auto !w-auto !p-1.5 !rounded-md"
                    :title="$t('MSLX 守护进程 API文档')"
                    @click="changeUrl('https://apidoc-mslx.mslmc.cn')"
                  >
                    <document-location-icon />
                  </t-button>
                  <div class="w-[1px] h-3 bg-zinc-200 dark:bg-zinc-700 mx-0.5"></div>
                  <t-button
                    variant="text"
                    theme="danger"
                    size="small"
                    class="hover:!bg-red-500/10 hover:!text-red-500 !h-auto !w-auto !p-1.5 !rounded-md"
                    :title="$t('重置 Key')"
                    @click="resetApiKey"
                  >
                    <refresh-icon />
                  </t-button>
                </div>
              </template>
            </t-input>
          </t-form-item>

          <template v-if="!isInternalNetwork()">
            <div class="h-px bg-dashed border-t border-dashed border-zinc-200/70 dark:border-zinc-700/60 my-6"></div>

            <t-form-item :label="$t('MSL 账户绑定')">
              <template #help>
                <span class="text-[11px] font-medium text-[var(--td-text-color-secondary)] mt-1.5 inline-block"
                  >{{ $t('绑定后可使用 MSL 账户一键快捷登录本控制台。') }}</span
                >
              </template>

              <div v-if="userInfo.openMSLID && userInfo.openMSLID !== '0'" class="flex items-center gap-3">
                <span
                  class="inline-flex items-center gap-1.5 px-3 py-1.5 rounded-lg bg-[var(--color-success)]/10 text-[var(--color-success)] font-bold text-xs border border-[var(--color-success)]/20 shadow-sm"
                >
                  <check-circle-icon size="15px" />
                  {{ $t('已绑定') }} <span class="font-mono ml-1 opacity-80">(UID: {{ userInfo.openMSLID }})</span>
                </span>
                <t-button
                  theme="danger"
                  variant="text"
                  size="small"
                  class="hover:!bg-red-500/10"
                  @click="handleUnbindMSL"
                >
                  {{ $t('解除绑定') }}
                </t-button>
              </div>

              <div v-else>
                <t-button
                  theme="primary"
                  variant="outline"
                  :loading="bindLoading"
                  class="!border-[var(--color-primary)]/30 hover:!bg-[var(--color-primary)]/10"
                  @click="handleBindMSL"
                >
                  <template #icon><link-icon /></template>
                  {{ $t('绑定 MSL 账户') }}
                </t-button>
              </div>
            </t-form-item>
          </template>

          <div class="h-px bg-dashed border-t border-dashed border-zinc-200/70 dark:border-zinc-700/60 my-6"></div>

          <t-form-item :label="$t('修改密码')">
            <t-switch v-model="securityState.changePassword" />
          </t-form-item>

          <div
            v-if="securityState.changePassword"
            class="bg-zinc-50/50 dark:bg-zinc-800/30 p-4 rounded-xl border border-[var(--td-component-border)] mt-4 w-full"
          >
            <t-form-item :label="$t('旧密码')" required-mark label-width="80">
              <t-input v-model="securityState.oldPassword" type="password" :placeholder="$t('请输入旧密码')">
                <template #prefix-icon><lock-on-icon class="opacity-60 text-zinc-400" /></template>
              </t-input>
            </t-form-item>

            <t-form-item :label="$t('新密码')" required-mark label-width="80" class="mt-4">
              <t-input v-model="securityState.newPassword" type="password" :placeholder="$t('请输入新密码')">
                <template #prefix-icon><lock-on-icon class="opacity-60 text-zinc-400" /></template>
              </t-input>
            </t-form-item>

            <t-form-item :label="$t('确认密码')" required-mark label-width="80" class="!mb-0 mt-4">
              <t-input v-model="securityState.confirmPassword" type="password" :placeholder="$t('请再次输入新密码确认')">
                <template #prefix-icon><check-circle-icon class="opacity-60 text-zinc-400" /></template>
              </t-input>
            </t-form-item>
          </div>

          <div class="mt-8 pt-5 border-t border-dashed border-zinc-200/70 dark:border-zinc-700/60">
            <t-button
              theme="primary"
              type="submit"
              :loading="submitLoading"
              class="!h-10 !w-full sm:!w-auto sm:!px-10 !font-bold tracking-widest !rounded-xl shadow-md shadow-[var(--color-primary-light)]/40 hover:shadow-[var(--color-primary-light)]/60 transition-shadow"
            >
              {{ $t('保存个人资料') }}
            </t-button>
          </div>
        </t-form>
      </div>
    </t-loading>
  </div>
</template>

<style scoped lang="less">
@reference "@/style/tailwind/index.css";

/* 首次渲染阶梯滑入动画 */
.list-item-anim {
  animation: slideUp 0.4s cubic-bezier(0.2, 0.8, 0.2, 1) backwards;
}

@keyframes slideUp {
  from {
    opacity: 0;
    transform: translateY(20px);
  }
  to {
    opacity: 1;
    transform: translateY(0);
  }
}

// 头像特效

@keyframes jellyPop {
  0% {
    transform: scale(1);
  }
  30% {
    transform: scale(0.85);
  }
  50% {
    transform: scale(1.15);
  }
  65% {
    transform: scale(0.95);
  }
  80% {
    transform: scale(1.05);
  }
  100% {
    transform: scale(1);
  }
}

@keyframes magicBurst {
  0% {
    box-shadow: 0 0 0 0 var(--color-primary);
    opacity: 0.8;
    transform: scale(1);
  }
  100% {
    box-shadow: 0 0 0 35px transparent;
    opacity: 0;
    transform: scale(1.2);
  }
}

.animate-jelly-pop {
  animation: jellyPop 0.6s cubic-bezier(0.25, 1, 0.5, 1) both;
}

.animate-magic-burst {
  animation: magicBurst 0.6s cubic-bezier(0.1, 0.8, 0.3, 1) both;
}
</style>
