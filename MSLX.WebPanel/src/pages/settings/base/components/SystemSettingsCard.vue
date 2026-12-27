<script setup lang="ts">
import { t } from '@/i18n';
import { getPageNodeId, getNodeTarget } from '@/utils/nodeTarget';
const targetNodeId = getPageNodeId();
import { computed, onMounted, reactive, ref } from 'vue';
import { MessagePlugin } from 'tdesign-vue-next';
import {
  ServerIcon,
  ControlPlatformIcon,
  BookIcon,
  LinkIcon,
  CloudDownloadIcon,
  RefreshIcon,
} from 'tdesign-icons-vue-next';
import { getSettings, updateSettings } from '@/api/settings';
import type { SettingsModel } from '@/api/model/settings';
import { changeUrl } from '@/router';
import { DOC_URLS } from '@/api/docs';
import { copyText } from '@/utils/clipboard';
import { useUpdateStore } from '@/store';
import { isInternalNetwork, generateRandomString } from '@/utils/tools';

const updateStore = useUpdateStore();

const loading = ref(false);
const submitLoading = ref(false);
const savedMode = ref(false);
const savedLinkKey = ref('');
const linkKeyChanged = computed(() => sysData.canManageNodeMode && sysData.isSlaveMode &&
  !sysData.linkKeyLocked && sysData.slaveLinkKey !== savedLinkKey.value);
const generateLinkKey = () => { sysData.slaveLinkKey = generateRandomString(32); };

const sysData = reactive<SettingsModel>({
  isSlaveMode: false,
  slaveLinkKey: '',
  canManageNodeMode: false,
  modeLocked: false,
  linkKeyLocked: false,
  allowNormalUserChangeUserName: true,
  allowNormalUserEditFrpConfig: true,
  allowNormalUserOfflineDownload: false,
  enableSsrfProtection: true,
  fireWallBanLocalAddr: false,
  openWebConsoleOnLaunch: true,
  neoForgeInstallerMirrors: 'MSL Mirrors',
  listenHost: 'localhost',
  listenPort: 1027,
  allowExternalAccess: false,
  isEmbeddedDaemon: false,
  oAuthMSLClientID: '',
  oAuthMSLClientSecret: '',
  downloadThreadCount: 5,
  enableCdnProxy: false,
  cdnProxyIpHeader: 'X-Forwarded-For',
  cdnProxySecretValue: '',
});

const mirrorOptions = [
  { label: t('官方源 (较慢)'), value: 'Official' },
  { label: t('MSL镜像源 (推荐)'), value: 'MSL Mirrors' },
  { label: t('MSL镜像源 - 备用'), value: 'MSL Mirrors Backup' },
];

const emit = defineEmits(['refresh']);
const isEmbeddedDaemon = computed(() => sysData.isEmbeddedDaemon);

const initData = async () => {
  loading.value = true;
  try {
    const sysRes = await getSettings(targetNodeId);
    Object.assign(sysData, sysRes);
    savedMode.value = sysRes.isSlaveMode ?? false;
    savedLinkKey.value = sysRes.slaveLinkKey ?? '';
    if (sysData.isEmbeddedDaemon) {
      sysData.fireWallBanLocalAddr = false;
      sysData.listenHost = 'localhost';
    }
  } catch (e: any) {
    MessagePlugin.error(e.message || t('系统设置加载失败'));
  } finally {
    loading.value = false;
  }
};

const onSysSubmit = async () => {
  submitLoading.value = true;
  try {
    if (sysData.isEmbeddedDaemon) {
      // 内置 Daemon 固定允许本机访问，并由“启用外部访问”控制监听范围。
      sysData.fireWallBanLocalAddr = false;
      sysData.listenHost = 'localhost';
    }
    const { isSlaveMode, slaveLinkKey, canManageNodeMode, modeLocked, linkKeyLocked, ...settings } = sysData;
    const payload: SettingsModel = settings;
    if (canManageNodeMode && !modeLocked && isSlaveMode !== savedMode.value) payload.isSlaveMode = isSlaveMode;
    if (canManageNodeMode && isSlaveMode && !linkKeyLocked && slaveLinkKey !== savedLinkKey.value)
      payload.slaveLinkKey = slaveLinkKey;
    await updateSettings(payload, targetNodeId);
    await initData();
    MessagePlugin.success(payload.slaveLinkKey !== undefined
      ? t('配对密钥已更新，全部主节点配对已解除，请使用新密钥重新配对')
      : t('系统设置保存成功'));
  } catch (error: any) {
    MessagePlugin.error(error.message);
  } finally {
    submitLoading.value = false;
  }
};

const handleRefresh = () => {
  initData();
  emit('refresh'); // 触发父组件更新其他部分
};

defineExpose({ initData });

const callbackUrl = ref('');

onMounted(() => {
  callbackUrl.value = new URL('/oauth/callback', getNodeTarget(targetNodeId).baseUrl).toString();
});
</script>

<template>
  <div
    class="design-card relative flex flex-col bg-[var(--td-bg-color-container)]/80 rounded-2xl border border-[var(--td-component-border)] shadow-sm transition-all duration-300"
  >
    <t-loading :loading="loading" show-overlay>
      <div class="p-5 sm:p-6 sm:px-8">
        <div
          class="flex items-center justify-between mb-6 pb-4 border-b border-dashed border-zinc-200/70 dark:border-zinc-700/60"
        >
          <div class="flex items-center gap-3">
            <div
              class="w-1.5 h-5 bg-[var(--color-primary)] rounded-full shadow-[0_0_8px_var(--color-primary-light)] opacity-90"
            ></div>
            <h2 class="text-lg font-bold text-[var(--td-text-color-primary)] m-0 leading-none tracking-tight">
              {{ $t('系统偏好设置') }}
            </h2>
          </div>
          <t-button variant="dashed" size="small" class="!bg-transparent" @click="handleRefresh">
            <template #icon><refresh-icon /></template>
            {{ $t('刷新数据') }}
          </t-button>
        </div>

        <t-form ref="sysForm" :data="sysData" :label-width="140" label-align="left" @submit="onSysSubmit">
          <div class="flex items-center gap-3 mt-2 mb-6">
            <span class="text-xs font-extrabold text-[var(--td-text-color-secondary)] uppercase tracking-widest"
              >{{ $t('守护进程') }}</span
            >
            <div class="h-px bg-zinc-200/60 dark:bg-zinc-700/60 flex-1"></div>
          </div>

          <template v-if="sysData.canManageNodeMode">
            <t-form-item :label="$t('运行模式')">
              <template #help>
                <span class="text-xs text-[var(--td-text-color-secondary)]">
                  {{ sysData.modeLocked ? $t('由启动参数 --slave 控制，移除参数并重启后可在此修改。') : $t('保存后立即生效。主节点已配对子节点时，请先解除配对再切换。') }}
                </span>
              </template>
              <t-radio-group v-model="sysData.isSlaveMode" :disabled="sysData.modeLocked">
                <t-radio :value="false">{{ $t('主节点') }}</t-radio>
                <t-radio :value="true">{{ $t('子节点') }}</t-radio>
              </t-radio-group>
            </t-form-item>
            <t-form-item v-if="sysData.isSlaveMode" :label="$t('配对密钥')">
              <template #help>
                <span class="text-xs text-[var(--td-text-color-secondary)]">
                  {{ sysData.linkKeyLocked ? $t('由启动参数 --linkkey 控制，移除参数并重启后可在此修改。') : $t('修改密钥并保存后，将解除全部主节点配对并断开远程连接，需使用新密钥重新配对。首次留空将自动生成。') }}
                </span>
              </template>
              <div class="flex w-full flex-wrap items-center gap-2 [&>.t-button]:!ml-0">
                <t-input v-model="sysData.slaveLinkKey" type="password" :disabled="sysData.linkKeyLocked"
                  :maxlength="256" autocomplete="new-password" class="!w-full sm:!w-80" :placeholder="$t('请输入配对密钥')" />
                <t-button type="button" variant="outline" :disabled="!sysData.slaveLinkKey" @click="copyText(sysData.slaveLinkKey || '')">{{ $t('复制') }}</t-button>
                <t-button type="button" variant="outline" :disabled="sysData.linkKeyLocked" @click="generateLinkKey">{{ $t('随机生成') }}</t-button>
                <t-alert v-if="linkKeyChanged" theme="warning" class="w-full"
                  :message="$t('配对密钥已修改，尚未生效。保存后将断开全部已配对主节点，需在主节点解除旧配对后使用新密钥重新配对。')" />
              </div>
            </t-form-item>
          </template>

          <t-form-item v-if="!isEmbeddedDaemon" :label="$t('软件更新')">
            <t-button
              theme="default"
              :loading="updateStore.loading"
              class="!bg-zinc-50 dark:!bg-zinc-800/50 hover:!bg-zinc-100 dark:hover:!bg-zinc-800 !border-zinc-200/80 dark:!border-zinc-700/80 !text-zinc-700 dark:!text-zinc-300"
              @click="updateStore.checkAppUpdate(true, targetNodeId)"
            >
              <template #icon><cloud-download-icon class="opacity-70" /></template>
              {{ $t('检查更新') }}
            </t-button>
          </t-form-item>

          <t-form-item :label="$t('自动打开控制台')">
            <template #help>
              <span class="text-[11px] font-medium text-[var(--td-text-color-secondary)] mt-1 inline-block"
                >{{ $t('MSLX 守护进程启动成功后，是否自动登录网页端控制台。') }}</span
              >
            </template>
            <t-switch v-model="sysData.openWebConsoleOnLaunch" />
          </t-form-item>

          <t-form-item :label="$t('安装镜像源')">
            <template #help>
              <span class="text-[11px] font-medium text-[var(--td-text-color-secondary)] mt-1 inline-block"
                >{{ $t('选择在自动安装 NeoForge / Forge 时所使用的镜像源。') }}</span
              >
            </template>
            <t-select v-model="sysData.neoForgeInstallerMirrors" :options="mirrorOptions" class="!w-full sm:!w-72" />
          </t-form-item>

          <t-form-item :label="$t('下载线程数量')">
            <template #help>
              <div class="flex flex-col gap-1 mt-1">
                <span class="text-[11px] font-medium text-[var(--td-text-color-secondary)]">
                  {{ $t('设置文件下载时的并行分块线程数量 (1-8，默认 5)。') }}
                </span>
                <span
                  v-if="sysData.downloadThreadCount > 5"
                  class="text-[11px] font-bold text-amber-500 flex items-center gap-1"
                >
                  {{ $t('⚠️ 提示：线程数量过大可能导致拒绝连接或下载中断！') }}
                </span>
              </div>
            </template>
            <div class="flex items-center gap-4 w-full sm:w-80">
              <t-slider v-model="sysData.downloadThreadCount" :min="1" :max="8" :step="1" class="flex-1" />
              <span class="text-xs font-bold w-8 text-right text-[var(--td-text-color-primary)]">
                {{ sysData.downloadThreadCount }}
              </span>
            </div>
          </t-form-item>

          <div class="flex items-center gap-3 mt-8 mb-6">
            <span class="text-xs font-extrabold text-[var(--td-text-color-secondary)] uppercase tracking-widest"
              >{{ $t('普通用户设置') }}</span
            >
            <div class="h-px bg-zinc-200/60 dark:bg-zinc-700/60 flex-1"></div>
          </div>

          <t-form-item :label="$t('允许普通用户改名')">
            <template #help>
              <span class="text-[11px] font-medium text-[var(--td-text-color-secondary)] mt-1 inline-block"
                >{{ $t('关闭后，除了全局管理员外，普通用户将无法在个人中心擅自变更自己的登录用户名。') }}</span
              >
            </template>
            <t-switch v-model="sysData.allowNormalUserChangeUserName" />
          </t-form-item>

          <t-form-item :label="$t('允许修改隧道配置')">
            <template #help>
              <span class="text-[11px] font-medium text-[var(--td-text-color-secondary)] mt-1 inline-block"
                >{{ $t('关闭后，除了全局管理员外，普通用户将无法修改自己拥有权限的 FRP 隧道配置文件。') }}</span
              >
            </template>
            <t-switch v-model="sysData.allowNormalUserEditFrpConfig" />
          </t-form-item>

          <t-form-item :label="$t('允许离线下载')">
            <template #help>
              <span class="text-[11px] font-medium text-[var(--td-text-color-secondary)] mt-1 inline-block"
                >{{ $t('开启后，普通用户（服主）可以使用离线下载功能下载任意链接到其服务器目录下。') }}</span
              >
            </template>
            <t-switch v-model="sysData.allowNormalUserOfflineDownload" />
          </t-form-item>

          <template v-if="!isInternalNetwork()">
            <div class="flex items-center gap-3 mt-8 mb-6">
              <span class="text-xs font-extrabold text-[var(--td-text-color-secondary)] uppercase tracking-widest"
                >MSL OAuth 2.0</span
              >
              <div class="h-px bg-zinc-200/60 dark:bg-zinc-700/60 flex-1"></div>
            </div>

            <t-form-item label="Client ID">
              <t-input v-model="sysData.oAuthMSLClientID" :placeholder="$t('请输入 Client ID')" class="!w-full sm:!w-96">
                <template #prefix-icon><server-icon class="opacity-60 text-zinc-400" /></template>
              </t-input>
            </t-form-item>

            <t-form-item label="Client Secret">
              <template #help>
                <span class="text-[11px] font-medium text-[var(--td-text-color-secondary)] mt-1 inline-block"
                  >{{ $t('配置 MSL OAuth 2.0 后即可使用您的 MSL 账号一键登录控制台。') }}</span
                >
              </template>
              <t-input
                v-model="sysData.oAuthMSLClientSecret"
                type="password"
                :placeholder="$t('请输入 Client Secret')"
                class="!w-full sm:!w-96"
              >
                <template #prefix-icon><control-platform-icon class="opacity-60 text-zinc-400" /></template>
              </t-input>
            </t-form-item>

            <t-form-item :label="$t('回调地址')">
              <template #help>
                <span class="text-[11px] font-medium text-[var(--td-text-color-secondary)] mt-1 inline-block"
                  >{{ $t('请将此地址复制并填入 MSL 用户中心 OAuth 应用配置的 [回调地址] 中。') }}</span
                >
              </template>
              <t-input
                :value="callbackUrl"
                readonly
                :placeholder="$t('正在获取当前域名...')"
                class="!w-full sm:!w-96 !bg-zinc-50/50 dark:!bg-zinc-900/30"
              >
                <template #prefix-icon><link-icon class="opacity-60 text-zinc-400" /></template>
                <template #suffix>
                  <t-button
                    variant="text"
                    shape="square"
                    class="hover:!bg-[var(--color-primary)]/10 hover:!text-[var(--color-primary)] !h-auto !w-auto !p-1.5 !rounded-md"
                    @click="copyText(callbackUrl, true, $t('回调地址复制成功'))"
                  >
                    <t-icon name="file-copy" />
                  </t-button>
                </template>
              </t-input>
            </t-form-item>

            <t-form-item :label="$t('配置教程')">
              <t-button
                theme="default"
                class="!bg-[var(--color-primary)]/10 !text-[var(--color-primary)] !border-none hover:!bg-[var(--color-primary)]/20"
                @click="changeUrl(DOC_URLS.msl_oauth)"
              >
                <template #icon><book-icon /></template>
                {{ $t('配置 MSL 账号快捷登录教程') }}
              </t-button>
            </t-form-item>
          </template>

          <div class="flex items-center gap-3 mt-8 mb-6">
            <span class="text-xs font-extrabold text-[var(--td-text-color-secondary)] uppercase tracking-widest"
              >{{ $t('网络与安全') }}</span
            >
            <div class="h-px bg-zinc-200/60 dark:bg-zinc-700/60 flex-1"></div>
          </div>

          <t-form-item :label="$t('离线下载 SSRF 保护')">
            <template #help>
              <span class="text-[11px] font-medium text-[var(--td-text-color-secondary)] mt-1 inline-block"
                >{{ $t('开启后将拦截任何指向局域网、云服务元数据的离线下载请求，强烈建议开启以确保安全。仅在您使用代理且导致下载误判失败时，才可酌情关闭此选项。') }}</span
              >
            </template>
            <t-switch v-model="sysData.enableSsrfProtection" />
          </t-form-item>

          <t-form-item v-if="!isEmbeddedDaemon" :label="$t('禁止本地访问')">
            <template #help>
              <span class="text-[11px] font-medium text-[var(--td-text-color-secondary)] mt-1 inline-block"
                >{{ $t('开启后将禁止本地回环地址访问，增强安全性。') }}</span
              >
            </template>
            <t-switch v-model="sysData.fireWallBanLocalAddr" />
          </t-form-item>

          <t-form-item v-if="isEmbeddedDaemon" :label="$t('启用外部访问')">
            <template #help>
              <span class="text-[11px] font-medium text-[var(--td-text-color-secondary)] mt-1 inline-block"
                >{{ $t('开启后，局域网内的其他设备可以通过当前端口访问网页控制台，修改后需重启 App 生效。') }}</span
              >
            </template>
            <t-switch v-model="sysData.allowExternalAccess" />
          </t-form-item>

          <t-form-item :label="isEmbeddedDaemon ? $t('监听端口') : $t('监听地址设置')">
            <template #help>
              <span
                v-if="isEmbeddedDaemon"
                class="text-[11px] font-medium text-[var(--td-text-color-secondary)] mt-1 inline-block"
                >{{ $t('设置内置守护进程的监听端口，修改后需重启 App 生效。') }}</span
              >
              <span v-else class="text-[11px] font-medium text-amber-500/80 dark:text-amber-500/70 mt-1 inline-block"
                >{{ $t('设置 MSLX 守护进程的监听地址。(需要重启守护进程生效，若不明白这是干什么的请一定不要修改！)') }}</span
              >
            </template>
            <div
              class="flex items-center gap-1.5 sm:gap-2 w-full max-w-full"
              :class="isEmbeddedDaemon ? 'sm:w-32' : 'sm:w-96'"
            >
              <div v-if="!isEmbeddedDaemon" class="flex-1 min-w-0">
                <t-input v-model="sysData.listenHost" placeholder="localhost">
                  <template #prefix-icon><server-icon class="opacity-60 text-zinc-400 hidden sm:block" /></template>
                </t-input>
              </div>
              <div v-if="!isEmbeddedDaemon" class="text-[var(--td-text-color-secondary)] font-extrabold pb-1 shrink-0">
                :
              </div>
              <div :class="isEmbeddedDaemon ? 'w-full' : 'w-20 sm:w-24 shrink-0'">
                <t-input v-model="sysData.listenPort" placeholder="1027" align="center">
                  <template #prefix-icon
                    ><control-platform-icon class="opacity-60 text-zinc-400 hidden sm:block"
                  /></template>
                </t-input>
              </div>
            </div>
          </t-form-item>

          <t-form-item :label="$t('CDN/反代真实IP')">
            <template #help>
              <span class="text-[11px] font-medium text-[var(--td-text-color-secondary)] mt-1 inline-block">
                {{ $t('开启后允许通过指定的请求头提取客户端真实 IP。') }}<br />
                {{ $t('建议配置下方的私密密钥，以防止恶意用户直接向服务器发送伪造的请求头。') }}<span
                  class="text-amber-500/90 dark:text-amber-500/80"
                  >{{ $t('修改此功能需重启 {0} 生效。', [isEmbeddedDaemon ? 'App' : $t('守护进程')]) }}</span
                >
              </span>
            </template>
            <t-switch v-model="sysData.enableCdnProxy" />
          </t-form-item>

          <template v-if="sysData.enableCdnProxy">
            <t-form-item :label="$t('IP来源字段')">
              <template #help>
                <span class="text-[11px] font-medium text-[var(--td-text-color-secondary)] mt-1 inline-block">
                  {{ $t('获取真实 IP 的请求头名称。默认：X-Forwarded-For，部分 CDN 可能是 CF-Connecting-IP 或 X-Real-IP。') }}
                </span>
              </template>
              <t-input v-model="sysData.cdnProxyIpHeader" class="!w-full sm:!w-96" />
            </t-form-item>

            <t-form-item :label="$t('请求头验证密钥')">
              <template #help>
                <span class="text-[11px] font-medium text-[var(--td-text-color-secondary)] mt-1 inline-block">
                  {{ $t('(可选但强烈建议) 安全防护：请在您的 CDN 回源规则或 Nginx 代理规则中强制添加请求头') }}
                  <code>X-MSLX-CDN-Secret-Key</code>{{ $t('，值为此处的密钥。') }}<br />
                  {{ $t('清空此密钥将不再校验请求头，存在被伪造 IP 的风险。') }}
                </span>
              </template>
              <t-input
                v-model="sysData.cdnProxySecretValue"
                type="password"
                :placeholder="$t('清空此密钥以关闭安全校验')"
                class="!w-full sm:!w-96"
              >
                <template #suffix>
                  <div class="flex items-center gap-1">
                    <t-button
                      variant="text"
                      size="small"
                      @click="sysData.cdnProxySecretValue = generateRandomString(32)"
                      >{{ $t('随机') }}</t-button
                    >
                    <t-button variant="text" size="small" theme="danger" @click="sysData.cdnProxySecretValue = ''"
                      >{{ $t('清空') }}</t-button
                    >
                  </div>
                </template>
              </t-input>
            </t-form-item>
          </template>

          <t-form-item :label="$t('远程访问')">
            <t-button
              theme="default"
              class="!bg-zinc-50 dark:!bg-zinc-800/50 hover:!bg-zinc-100 dark:hover:!bg-zinc-800 !border-zinc-200/80 dark:!border-zinc-700/80 !text-zinc-700 dark:!text-zinc-300"
              @click="changeUrl(DOC_URLS.remote_access)"
            >
              <template #icon><book-icon class="opacity-70" /></template>
              {{ $t('配置远程访问说明') }}
            </t-button>
          </t-form-item>

          <div class="mt-8 pt-5 border-t border-dashed border-zinc-200/70 dark:border-zinc-700/60">
            <t-button
              theme="primary"
              type="submit"
              :loading="submitLoading"
              class="!h-10 !w-full sm:!w-auto sm:!px-10 !font-bold tracking-widest !rounded-xl shadow-md shadow-[var(--color-primary-light)]/40 hover:shadow-[var(--color-primary-light)]/60 transition-shadow"
            >
              {{ $t('保存系统设置') }}
            </t-button>
          </div>
        </t-form>
      </div>
    </t-loading>
  </div>
</template>

<style scoped>
@reference "@/style/tailwind/index.css";
</style>
