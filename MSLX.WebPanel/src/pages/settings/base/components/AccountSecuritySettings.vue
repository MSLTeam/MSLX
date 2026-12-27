<script setup lang="ts">
import { locale, t } from '@/i18n';
import { computed, onBeforeUnmount, onDeactivated, reactive, ref, watch } from 'vue';
import { MessagePlugin } from 'tdesign-vue-next';
import QrcodeVue from 'qrcode.vue';
import { securityPost, type AccountSecurity, type Ceremony } from '@/api/accountSecurity';
import { createPasskey, passkeySupported, passkeyCancelled, signalPasskeys } from '@/utils/passkey';
import { useUserStore } from '@/store';

const props = defineProps<{ security?: AccountSecurity; userId: string }>();
const emit = defineEmits<{ refresh: [] }>();
const store = useUserStore();
const busy = ref(false);
const visible = ref(false);
const action = ref<'enable' | 'disable' | 'register' | 'delete'>('enable');
const credentialId = ref('');
const form = reactive({ password: '', twoFactorCode: '', name: '' });
const setup = ref<{ setupId: string; secret: string; uri: string }>();
const recoveryCodes = ref<string[]>([]);
let abort: AbortController | undefined;
const canPasskey = computed(() => passkeySupported(store.baseUrl));
const title = computed(
  () =>
    ({ enable: t('启用 TOTP 二步验证'), disable: t('关闭 TOTP 二步验证'), register: t('新增通行密钥'), delete: t('删除通行密钥') })[
      action.value
    ],
);
const needsCode = computed(() => !!props.security?.totpEnabled || !!setup.value);
const rules = computed(() => ({
  password: [{ required: true, message: t('请输入当前密码'), type: 'error' as const }],
  twoFactorCode: [{ required: needsCode.value, message: t('请输入新的动态码或恢复码'), type: 'error' as const }],
  name: [{ required: action.value === 'register', message: t('请输入通行密钥名称'), type: 'error' as const }],
}));
function clear() {
  abort?.abort();
  setup.value = undefined;
  form.password = '';
  form.twoFactorCode = '';
  form.name = '';
}
function open(next: typeof action.value, id = '') {
  clear();
  action.value = next;
  credentialId.value = id;
  visible.value = true;
}
function close() {
  if (!busy.value) {
    visible.value = false;
    clear();
  }
}
watch(visible, (value) => {
  if (!value) clear();
});
onBeforeUnmount(() => {
  clear();
  recoveryCodes.value = [];
});
onDeactivated(() => {
  visible.value = false;
  clear();
  recoveryCodes.value = [];
});
watch(
  () => props.security?.passkeys,
  (keys) => {
    if (keys && props.userId) void signalPasskeys(props.userId, keys);
  },
  { immediate: true },
);

async function submit({ validateResult }: any) {
  if (validateResult !== true || busy.value) return;
  busy.value = true;
  const proof = { password: form.password, twoFactorCode: form.twoFactorCode || undefined };
  try {
    let result: { token: string; recoveryCodes?: string[] };
    if (action.value === 'enable') {
      if (!setup.value) {
        setup.value = await securityPost('totp/setup', proof);
        return;
      }
      result = await securityPost('totp/enable', { ...proof, setupId: setup.value.setupId });
      recoveryCodes.value = result.recoveryCodes || [];
    } else if (action.value === 'disable') result = await securityPost('totp/disable', proof);
    else if (action.value === 'register') {
      abort = new AbortController();
      const { challengeId, options } = await securityPost<Ceremony>('passkeys/options', { ...proof, name: form.name });
      const credential = await createPasskey(options, abort.signal);
      result = await securityPost('passkeys/verify', { challengeId, credential });
    } else result = await securityPost(`passkeys/delete/${encodeURIComponent(credentialId.value)}`, proof);
    store.setSessionToken(result.token);
    visible.value = false;
    clear();
    emit('refresh');
    MessagePlugin.success(t('安全设置已更新，其他旧会话已失效'));
  } catch (error: any) {
    if (!passkeyCancelled(error)) MessagePlugin.error(error.message || t('安全设置更新失败'));
    if (action.value === 'register') form.twoFactorCode = '';
  } finally {
    busy.value = false;
  }
}
function formatDate(value: string) {
  return new Date(value).toLocaleString(locale, {
    year: 'numeric',
    month: '2-digit',
    day: '2-digit',
    hour: '2-digit',
    minute: '2-digit',
    hour12: false,
  });
}
async function copyRecoveryCodes() {
  try {
    await navigator.clipboard.writeText(recoveryCodes.value.join('\n'));
    MessagePlugin.success(t('恢复码已复制，请离线保存'));
  } catch {
    MessagePlugin.warning(t('无法自动复制，请手动选择保存恢复码'));
  }
}
</script>
<template>
  <section
    v-if="userId && userId !== 'system-admin'"
    class="security-settings design-card relative flex flex-col bg-[var(--td-bg-color-container)]/80 rounded-2xl border border-[var(--td-component-border)] shadow-sm"
  >
    <div class="p-5 sm:p-6 sm:px-8">
      <div
        class="security-header flex items-center gap-3 mb-6 pb-4 border-b border-dashed border-zinc-200/70 dark:border-zinc-700/60"
      >
        <div
          class="w-1.5 h-6 bg-[var(--color-primary)] rounded-full shadow-[0_0_8px_var(--color-primary-light)] opacity-90"
        ></div>
        <div class="flex flex-col">
          <h2 class="text-lg font-bold text-[var(--td-text-color-primary)] m-0 leading-none tracking-tight">
            {{ $t('登录安全') }}
          </h2>
          <span class="text-[11px] sm:text-xs text-[var(--td-text-color-secondary)] mt-1.5"
            >{{ $t('管理二步验证与通行密钥，保护账户登录。') }}</span
          >
        </div>
      </div>
      <div class="security-row">
        <div class="security-summary">
          <strong>{{ $t('二步验证') }}</strong>
          <p>{{ $t('使用验证器生成动态码，在密码验证后确认身份。') }}</p>
          <span v-if="security?.totpEnabled" class="enabled"
            >{{ $t('已启用 · 剩余 {0} 个恢复码', [security.recoveryCodesRemaining]) }}</span
          ><span v-else>{{ $t('尚未启用') }}</span>
        </div>
        <t-button
          theme="default"
          variant="outline"
          class="security-action !h-10 !px-5 !rounded-xl !font-medium"
          @click="open(security?.totpEnabled ? 'disable' : 'enable')"
          >{{ security?.totpEnabled ? $t('关闭验证') : $t('启用验证') }}</t-button
        >
      </div>
      <div class="passkey-section">
        <div class="security-row">
          <div class="security-summary">
            <strong>{{ $t('通行密钥') }}</strong>
            <p>{{ $t('使用指纹、设备 PIN 或安全密钥快捷登录。') }}</p>
            <span v-if="security?.passkeys?.length">{{ $t('已绑定 {0} 个通行密钥', [security.passkeys.length]) }}</span>
            <span v-if="!canPasskey">{{ $t('绑定需使用同源 HTTPS 域名或 localhost，并使用支持通行密钥的浏览器。') }}</span>
          </div>
          <t-button
            v-if="canPasskey"
            theme="default"
            variant="outline"
            :disabled="busy"
            class="security-action !h-10 !px-5 !rounded-xl !font-medium"
            @click="open('register')"
          >
            <template #icon><t-icon name="add" /></template>{{ $t('新增通行密钥') }}
          </t-button>
        </div>
        <ul v-if="security?.passkeys?.length" class="passkey-list" :aria-label="$t('已绑定的通行密钥')">
          <li v-for="key in security.passkeys" :key="key.id" class="passkey-item design-card">
            <div class="passkey-identity">
              <div class="passkey-symbol" aria-hidden="true"><t-icon name="secured" /></div>
              <div class="passkey-name">
                <strong>{{ key.name }}</strong>
                <span>{{ key.rpId }}</span>
              </div>
            </div>
            <dl class="passkey-details">
              <div>
                <dt>{{ $t('创建时间') }}</dt>
                <dd>
                  <time :datetime="key.createdAt">{{ formatDate(key.createdAt) }}</time>
                </dd>
              </div>
              <div>
                <dt>{{ $t('上次使用') }}</dt>
                <dd>
                  <time v-if="key.lastUsedAt" :datetime="key.lastUsedAt">{{ formatDate(key.lastUsedAt) }}</time
                  ><span v-else>{{ $t('尚未使用') }}</span>
                </dd>
              </div>
            </dl>
            <t-button
              theme="danger"
              variant="outline"
              :disabled="busy"
              :aria-label="$t('删除通行密钥 {0}', [key.name])"
              class="passkey-delete !h-10 !px-4 !rounded-xl !font-medium"
              @click="open('delete', key.id)"
            >
              <template #icon><t-icon name="delete" /></template>{{ $t('删除') }}
            </t-button>
          </li>
        </ul>
        <div v-else class="passkey-empty">
          <t-icon name="secured" aria-hidden="true" /><span>{{ $t('尚未绑定通行密钥') }}</span>
        </div>
      </div>
    </div>
    <t-dialog
      v-model:visible="visible"
      :header="title"
      :footer="false"
      :close-on-overlay-click="false"
      :close-btn="!busy"
      :close-on-esc-keydown="!busy"
      width="min(480px, 94vw)"
      attach="body"
    >
      <t-form :data="form" :rules="rules" label-align="top" @submit="submit">
        <p v-if="action === 'delete'">{{ $t('删除后，此通行密钥将无法再登录当前账户。') }}</p>
        <t-form-item :label="$t('当前密码')" name="password"
          ><t-input
            v-model="form.password"
            type="password"
            autocomplete="current-password"
            :disabled="busy || !!setup"
            :maxlength="1024"
        /></t-form-item>
        <t-form-item v-if="action === 'register'" :label="$t('通行密钥名称')" name="name"
          ><t-input v-model="form.name" :placeholder="$t('例如：我的 MacBook')" :maxlength="64"
        /></t-form-item>
        <div v-if="setup" class="totp-setup">
          <div class="qr-code"><qrcode-vue :value="setup.uri" :size="176" level="M" /></div>
          <p>{{ $t('使用验证器扫描二维码，也可手动输入密钥：') }}</p>
          <code>{{ setup.secret }}</code>
          <p>{{ $t('动态码每 30 秒更新；已使用的动态码不能再次使用。') }}</p>
        </div>
        <t-form-item v-if="needsCode" :label="setup ? $t('验证器动态码') : $t('动态码或恢复码')" name="twoFactorCode"
          ><t-input v-model="form.twoFactorCode" autocomplete="one-time-code" :maxlength="64"
        /></t-form-item>
        <div class="dialog-actions">
          <t-button variant="outline" :disabled="busy" @click="close">{{ $t('取消') }}</t-button
          ><t-button type="submit" :loading="busy">{{
            action === 'enable' && !setup ? $t('生成绑定二维码') : $t('确认')
          }}</t-button>
        </div>
      </t-form>
    </t-dialog>
    <t-dialog
      :visible="recoveryCodes.length > 0"
      :header="$t('保存一次性恢复码')"
      :footer="false"
      :close-on-overlay-click="false"
      :close-on-esc-keydown="false"
      :close-btn="false"
      width="min(540px, 94vw)"
      attach="body"
    >
      <p>{{ $t('恢复码仅显示这一次。验证器丢失时，可在密码验证后使用；每个恢复码只能使用一次。') }}</p>
      <pre class="recovery-codes">{{ recoveryCodes.join('\n') }}</pre>
      <div class="dialog-actions">
        <t-button variant="outline" @click="copyRecoveryCodes">{{ $t('复制恢复码') }}</t-button
        ><t-button @click="recoveryCodes = []">{{ $t('我已妥善保存') }}</t-button>
      </div>
    </t-dialog>
  </section>
</template>
<style scoped>
.security-settings {
  color: var(--td-text-color-primary);
  container-type: inline-size;
}
.security-row {
  display: flex;
  justify-content: space-between;
  align-items: center;
  gap: 20px;
}
.security-summary {
  min-width: 0;
}
.security-summary strong {
  font-size: 14px;
  font-weight: 600;
}
.security-summary p {
  margin: 6px 0;
}
.security-summary p,
.security-summary > span {
  color: var(--td-text-color-secondary);
  font-size: 12px;
  line-height: 1.6;
}
.security-summary > span {
  display: block;
}
.security-summary > .enabled {
  color: var(--td-success-color);
}
.security-action {
  flex-shrink: 0;
}
.passkey-section {
  margin-block-start: 24px;
  padding-block-start: 24px;
  border-block-start: 1px dashed var(--td-component-border);
}
.passkey-list {
  display: grid;
  gap: 12px;
  list-style: none;
  padding: 0;
  margin: 20px 0 0;
}
.passkey-item {
  display: grid;
  grid-template-columns: minmax(160px, 1fr) minmax(280px, 1fr) auto;
  align-items: center;
  gap: 24px;
  padding: 20px;
  background: var(--td-bg-color-container);
  border: 1px solid var(--td-component-border);
  border-radius: 12px;
}
.passkey-identity {
  display: flex;
  align-items: center;
  gap: 12px;
  min-width: 0;
}
.passkey-symbol {
  display: grid;
  place-items: center;
  width: 40px;
  height: 40px;
  flex-shrink: 0;
  border: 1px solid var(--td-component-border);
  border-radius: 12px;
  color: var(--td-text-color-secondary);
  font-size: 20px;
}
.passkey-name {
  display: flex;
  flex-direction: column;
  gap: 5px;
  min-width: 0;
  overflow-wrap: anywhere;
}
.passkey-name strong {
  font-size: 14px;
  line-height: 1.5;
  font-weight: 600;
}
.passkey-name > span {
  color: var(--td-text-color-secondary);
  font-size: 12px;
  line-height: 1.5;
}
.passkey-details {
  display: grid;
  grid-template-columns: 1fr 1fr;
  gap: 20px;
  margin: 0;
  min-width: 0;
}
.passkey-details > div {
  min-width: 0;
}
.passkey-details dt {
  color: var(--td-text-color-secondary);
  font-size: 11px;
  line-height: 1.5;
}
.passkey-details dd {
  margin: 6px 0 0;
  font-size: 12px;
  line-height: 1.6;
  font-variant-numeric: tabular-nums;
  overflow-wrap: anywhere;
}
.passkey-empty {
  display: flex;
  align-items: center;
  gap: 8px;
  margin-block-start: 16px;
  padding-block: 12px;
  color: var(--td-text-color-secondary);
  font-size: 12px;
}
@container (max-width: 680px) {
  .passkey-item {
    grid-template-columns: minmax(0, 1fr) auto;
    gap: 16px;
    padding: 16px;
  }
  .passkey-delete {
    grid-column: 2;
    grid-row: 1;
  }
  .passkey-details {
    grid-column: 1 / -1;
    padding-block-start: 14px;
    border-block-start: 1px solid var(--td-component-border);
    gap: 16px;
  }
}
@container (max-width: 440px) {
  .security-row {
    align-items: stretch;
    flex-direction: column;
    gap: 12px;
  }
  .security-action {
    align-self: flex-start;
  }
}
.dialog-actions {
  display: flex;
  justify-content: flex-end;
  gap: 12px;
  margin-top: 20px;
  flex-wrap: wrap;
}
.totp-setup {
  text-align: center;
  margin: 16px 0;
  overflow-wrap: anywhere;
}
.qr-code {
  display: inline-flex;
  padding: 12px;
  background: white;
  border-radius: 8px;
}
.recovery-codes {
  padding: 16px;
  font-size: 12px;
  line-height: 2;
  overflow: auto;
  background: var(--td-bg-color-secondarycontainer);
  border-radius: 8px;
}
</style>
