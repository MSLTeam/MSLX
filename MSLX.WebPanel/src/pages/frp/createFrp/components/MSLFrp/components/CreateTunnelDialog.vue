<script setup lang="ts">
import { t } from '@/i18n';
import { ref, reactive, computed, onMounted, onUnmounted, watch } from 'vue';
import { MessagePlugin } from 'tdesign-vue-next';
import { request } from '@/utils/request';
import { generateRandomString } from '@/utils/tools';
import { changeUrl } from '@/router';

interface NodeInfo {
  id: number;
  node: string;
  domain: string;
  ip: string;
  port: number;
  min_open_port: number;
  max_open_port: number;
  udp_support: number;
  http_support: number;
  kcp_support: number;
  wss_support?: number;
  need_real_name: number;
  is_non_mainland?: number;
  bandwidth: number;
  allow_user_group: number;
  remarks: string;
  status: number;
}

const props = defineProps<{
  visible: boolean;
  token: string;
}>();

const emit = defineEmits(['update:visible', 'success']);

const loading = ref(false);
const submitting = ref(false);
const nodes = ref<NodeInfo[]>([]);

const form = reactive({
  nodeId: null as number | null,
  type: 'tcp',
  localIP: '127.0.0.1',
  localPort: '25565',
  remotePort: '',
  name: '',
  remarks: t('无'),
  bindDomains: [] as string[],
  domainDraft: '',
  autoTls: false,
  protocol: 'tcp',
  use_kcp: false,
  extra_config: '',
});

const selectedNode = computed(() => nodes.value.find((n) => n.id === form.nodeId) || null);
const isWebTunnel = computed(() => form.type === 'http' || form.type === 'https');
const autoTlsEnabled = computed(() => form.type === 'https' && form.autoTls);
const remotePortRange = computed(() => {
  if (!selectedNode.value) return '';
  const { min_open_port, max_open_port } = selectedNode.value;
  if (!min_open_port || !max_open_port) return '';
  return `${min_open_port} - ${max_open_port}`;
});

const maxDomains = 32;
const dnsLabel = /^[a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?$/;
const domainError = ref('');
const copyStatus = ref('');
let copyStatusTimer: ReturnType<typeof setTimeout> | undefined;
let lastCopyMessage = '';

const draftDomain = computed(() => form.domainDraft.trim().toLowerCase().replace(/\.$/, ''));
const domainsForDns = computed(() => {
  const draft = draftDomain.value;
  return isDomain(draft) && !form.bindDomains.includes(draft) ? [...form.bindDomains, draft] : form.bindDomains;
});

const dnsRecord = computed(() => {
  const target = selectedNode.value?.domain?.trim() || selectedNode.value?.ip?.trim();
  if (!target) return null;
  if (target.includes(':')) return { type: 'AAAA', target };
  if (/^\d+(\.\d+){3}$/.test(target)) return { type: 'A', target };
  return { type: 'CNAME', target };
});

function isDomain(domain: string) {
  const host = domain.replace(/^\*\./, '');
  const labels = host.split('.');
  return (
    domain.length <= 253 &&
    labels.length > 1 &&
    !/^\d+(\.\d+){3}$/.test(host) &&
    labels.every((label) => dnsLabel.test(label))
  );
}

function addDomain() {
  const domain = draftDomain.value;
  if (!domain) return true;
  if (!isDomain(domain)) {
    domainError.value = t('请输入完整域名，例如 site.example.com');
    return false;
  }
  if (form.bindDomains.includes(domain)) {
    domainError.value = t('该域名已添加');
    return false;
  }
  if (form.bindDomains.length >= maxDomains) {
    domainError.value = t('最多绑定 {0} 个域名', [maxDomains]);
    return false;
  }
  form.bindDomains.push(domain);
  form.domainDraft = '';
  domainError.value = '';
  return true;
}

function onDomainEnter(event: KeyboardEvent) {
  if (event.isComposing || event.key === 'Process' || event.keyCode === 229) return;
  event.preventDefault();
  addDomain();
}

function removeDomain(domain: string) {
  form.bindDomains = form.bindDomains.filter((item) => item !== domain);
  domainError.value = '';
}

function legacyCopy(text: string) {
  const previousFocus = document.activeElement as HTMLElement | null;
  const field = Object.assign(document.createElement('textarea'), { value: text });
  field.setAttribute('readonly', '');
  field.style.cssText = 'position:fixed;inset-block-start:0;opacity:0';
  document.body.append(field);
  field.select();
  try {
    return document.execCommand('copy');
  } finally {
    field.remove();
    previousFocus?.focus({ preventScroll: true });
  }
}

function announceCopy(message: string) {
  clearTimeout(copyStatusTimer);
  copyStatus.value = '';
  const nextMessage = message === lastCopyMessage ? `${message}\u00A0` : message;
  lastCopyMessage = message;
  requestAnimationFrame(() => {
    copyStatus.value = nextMessage;
  });
  copyStatusTimer = setTimeout(() => {
    copyStatus.value = '';
  }, 2000);
}

async function copyDnsTarget() {
  if (!dnsRecord.value) return;
  try {
    if (navigator.clipboard?.writeText) {
      await navigator.clipboard.writeText(dnsRecord.value.target);
    } else if (!legacyCopy(dnsRecord.value.target)) {
      throw new Error('copy failed');
    }
    MessagePlugin.success(t('记录值已复制'));
    announceCopy(t('记录值已复制'));
  } catch {
    if (legacyCopy(dnsRecord.value.target)) {
      MessagePlugin.success(t('记录值已复制'));
      announceCopy(t('记录值已复制'));
      return;
    }
    MessagePlugin.error(t('复制失败，请手动复制记录值'));
    announceCopy(t('复制失败'));
  }
}

const groupedNodes = computed(() => {
  const groups = [
    { label: t('免费节点'), value: 0, children: [] as NodeInfo[] },
    { label: t('高级节点'), value: 1, children: [] as NodeInfo[] },
    { label: t('超级节点'), value: 2, children: [] as NodeInfo[] },
  ];
  nodes.value.forEach((node) => {
    const group = groups.find((g) => g.value === node.allow_user_group);
    if (group) group.children.push(node);
  });
  return groups.filter((g) => g.children.length > 0);
});

const generateRandomData = () => {
  if (selectedNode.value) {
    const minPort = selectedNode.value.min_open_port || 10000;
    const maxPort = selectedNode.value.max_open_port || 60000;
    form.remotePort = (Math.floor(Math.random() * (maxPort - minPort + 1)) + minPort).toString();
    if (form.type === 'udp' && !selectedNode.value.udp_support) {
      form.type = 'tcp';
    }
    if (isWebTunnel.value && !selectedNode.value.http_support) {
      form.type = 'tcp';
    }
    if (form.protocol === 'kcp' && selectedNode.value.kcp_support !== 1) {
      form.protocol = 'tcp';
    }
    if (form.protocol === 'wss' && selectedNode.value.wss_support !== 1) {
      form.protocol = 'tcp';
    }
  }
  form.name = generateRandomString(8);
};

const fetchNodes = async () => {
  loading.value = true;
  try {
    const res = await request.get({
      url: '/api/frp/nodeList',
      baseURL: 'https://user.mslmc.net',
      headers: { Authorization: `Bearer ${props.token}` },
    });
    if (res.code === 200) {
      nodes.value = res.data;
      if (props.visible && nodes.value.length > 0 && !form.nodeId) {
        form.nodeId = nodes.value[0].id;
        generateRandomData();
      }
    }
  } catch (e: any) {
    MessagePlugin.error(t('加载节点失败: {0}', [e.message]));
  } finally {
    loading.value = false;
  }
};

watch(
  () => props.visible,
  (val) => {
    if (val) {
      domainError.value = '';
      if (nodes.value.length > 0) {
        if (!form.nodeId) form.nodeId = nodes.value[0].id;
        generateRandomData();
      } else {
        fetchNodes();
      }
    }
  },
);

const handleConfirm = async () => {
  if (!form.nodeId || submitting.value) return;
  if (isWebTunnel.value) {
    if (!addDomain()) return;
    if (!form.bindDomains.length) {
      domainError.value = t('请至少绑定一个域名');
      return;
    }
    if (autoTlsEnabled.value && form.bindDomains.some((domain) => domain.startsWith('*.'))) {
      domainError.value = t('AutoTLS 暂不支持通配符域名');
      return;
    }
  }
  submitting.value = true;
  try {
    const res = await request.post({
      url: '/api/frp/addTunnel',
      baseURL: 'https://user.mslmc.net',
      headers: { Authorization: `Bearer ${props.token}` },
      data: {
        id: form.nodeId,
        type: form.type,
        local_ip: form.localIP,
        local_port: form.localPort,
        ...(isWebTunnel.value ? {} : { remote_port: form.remotePort }),
        name: form.name,
        remarks: form.remarks,
        ...(isWebTunnel.value && form.bindDomains.length > 1
          ? { bind_domains: [...form.bindDomains] }
          : { bind_domain: isWebTunnel.value ? form.bindDomains[0] : '' }),
        auto_tls: autoTlsEnabled.value,
        protocol: form.protocol,
        use_kcp: form.protocol === 'kcp',
        extra_config: form.extra_config || null,
      },
    });
    if (res.code === 200) {
      MessagePlugin.success(
        autoTlsEnabled.value
          ? t('创建成功，请完成域名解析，并使用支持 AutoTLS 的 MSLFrp 启动隧道。')
          : t('创建成功'),
      );
      emit('success');
      emit('update:visible', false);
    } else {
      MessagePlugin.error(res.msg || t('创建失败'));
    }
  } catch (e: any) {
    MessagePlugin.error(e?.response?.data?.msg || e?.responseData?.msg || e?.message || t('隧道创建失败'));
  } finally {
    submitting.value = false;
  }
};

onMounted(() => {
  if (props.token) fetchNodes();
});

onUnmounted(() => {
  clearTimeout(copyStatusTimer);
});
</script>

<template>
  <t-dialog
    attach="body"
    :visible="visible"
    :header="$t('新建隧道')"
    width="min(848px, calc(100vw - 24px))"
    placement="center"
    :confirm-btn="{ content: $t('提交创建'), loading: submitting }"
    @confirm="handleConfirm"
    @close="emit('update:visible', false)"
  >
    <t-loading :loading="loading">
      <div class="-my-2 max-h-[min(66dvh,calc(100dvh-260px))] overflow-y-auto overflow-x-hidden overscroll-contain pr-1 -mr-1">
        <form class="m-0" @submit.prevent="handleConfirm">
          <div class="grid grid-cols-1 md:grid-cols-[minmax(0,1fr)_minmax(0,1.12fr)] items-start gap-5 md:gap-6">
            <section class="flex min-w-0 flex-col gap-3.5 text-left">
              <h3 class="m-0 text-sm font-bold text-[var(--td-text-color-primary)]">{{ $t('基本设置') }}</h3>

              <div class="flex flex-col gap-1.5">
                <label class="text-sm font-medium text-zinc-700 dark:text-zinc-300">{{ $t('选择节点') }}</label>
                <div class="flex items-center gap-2 w-full">
                  <t-select v-model="form.nodeId" :placeholder="$t('请选择节点')" class="min-w-0 flex-1" @change="generateRandomData">
                    <t-option-group v-for="group in groupedNodes" :key="group.value" :label="group.label">
                      <t-option v-for="node in group.children" :key="node.id" :value="node.id" :label="node.node">
                        <div class="flex justify-between items-center w-full">
                          <span class="truncate">{{ node.node }}</span>
                          <div class="flex gap-1.5 shrink-0 ml-3">
                            <t-tag size="small" variant="outline" theme="primary">{{ node.bandwidth }}M</t-tag>
                            <t-tag size="small" :theme="node.status === 1 ? 'success' : 'danger'">
                              {{ node.status === 1 ? $t('在线') : $t('离线') }}
                            </t-tag>
                          </div>
                        </div>
                      </t-option>
                    </t-option-group>
                  </t-select>
                  <t-button
                    type="button"
                    variant="outline"
                    class="shrink-0"
                    @click="changeUrl('https://user.mslmc.net/frp/createTunnel')"
                  >
                    {{ $t('前往源站创建') }}
                  </t-button>
                </div>
              </div>

              <div v-if="selectedNode" class="flex flex-col gap-1.5">
                <span class="text-sm font-medium text-zinc-700 dark:text-zinc-300">{{ $t('节点详情') }}</span>
                <div class="w-full flex flex-col gap-2">
                  <div class="flex gap-1.5 flex-wrap">
                    <t-tag size="small" variant="outline" theme="primary">{{ selectedNode.bandwidth }}Mbps</t-tag>
                    <t-tag v-if="remotePortRange" size="small" variant="outline" theme="default">
                      {{ $t('端口 {0}', [remotePortRange]) }}
                    </t-tag>
                    <t-tag size="small" variant="light" :theme="selectedNode.is_non_mainland === 1 ? 'primary' : 'success'">
                      {{ selectedNode.is_non_mainland === 1 ? $t('非大陆') : $t('大陆节点') }}
                    </t-tag>
                    <t-tag v-if="selectedNode.kcp_support === 1" size="small" variant="outline" theme="primary">KCP</t-tag>
                    <t-tag v-if="selectedNode.wss_support === 1" size="small" variant="outline" theme="success">WSS</t-tag>
                    <t-tag size="small" :theme="selectedNode.need_real_name ? 'success' : 'warning'">
                      {{ selectedNode.need_real_name ? $t('需要实名认证') : $t('无需实名认证') }}
                    </t-tag>
                    <t-tag size="small" :theme="selectedNode.status === 1 ? 'success' : 'danger'">
                      {{ $t('节点状态：{0}', [selectedNode.status === 1 ? $t('在线') : $t('离线')]) }}
                    </t-tag>
                  </div>
                  <div class="max-h-32 overflow-y-auto bg-[var(--td-bg-color-secondarycontainer)] rounded-[var(--td-radius-medium)] p-2.5 border border-dashed border-[var(--td-component-border)]">
                    <pre class="m-0 whitespace-pre-wrap break-all text-xs text-[var(--td-text-color-primary)] leading-relaxed">{{ selectedNode.remarks || $t('此节点暂无备注') }}</pre>
                  </div>
                </div>
              </div>

              <div class="flex flex-col gap-1.5">
                <label class="text-sm font-medium text-zinc-700 dark:text-zinc-300">{{ $t('隧道类型') }}</label>
                <t-select v-model="form.type" class="w-full">
                  <t-option label="TCP" value="tcp" />
                  <t-option v-if="selectedNode?.udp_support" label="UDP" value="udp" />
                  <t-option v-if="selectedNode?.http_support" label="HTTP" value="http" />
                  <t-option v-if="selectedNode?.http_support" label="HTTPS" value="https" />
                </t-select>
              </div>

              <div class="flex flex-col gap-1.5">
                <label for="tunnel-name" class="text-sm font-medium text-zinc-700 dark:text-zinc-300">{{ $t('隧道名称') }}</label>
                <t-input id="tunnel-name" v-model="form.name" />
              </div>

              <div class="flex flex-col gap-1.5">
                <label for="tunnel-remarks" class="text-sm font-medium text-zinc-700 dark:text-zinc-300">{{ $t('备注说明') }}</label>
                <t-input id="tunnel-remarks" v-model="form.remarks" />
              </div>

              <details class="group border-t border-[var(--td-component-border)] pt-3">
                <summary class="flex min-h-7 cursor-pointer list-none items-center gap-1.5 text-sm font-medium text-[var(--td-text-color-secondary)] hover:text-[var(--color-primary)] [&::-webkit-details-marker]:hidden">
                  <svg
                    viewBox="0 0 16 16"
                    fill="none"
                    stroke="currentColor"
                    stroke-width="1.5"
                    aria-hidden="true"
                    class="size-3.5 transition-transform group-open:rotate-90"
                  >
                    <path stroke-linecap="round" stroke-linejoin="round" d="m6 4 4 4-4 4" />
                  </svg>
                  {{ $t('额外参数') }}
                </summary>
                <div class="mt-2">
                  <t-textarea
                    v-model="form.extra_config"
                    :autosize="{ minRows: 2 }"
                    :placeholder="$t('选填，高级配置参数（不懂请留空！！！）')"
                  />
                </div>
              </details>
            </section>

            <section class="flex min-w-0 flex-col gap-3.5 rounded-xl border border-[var(--td-component-border)] bg-[var(--td-bg-color-secondarycontainer)]/50 p-4 sm:p-5 text-left">
              <h3 class="m-0 text-sm font-bold text-[var(--td-text-color-primary)]">{{ $t('连接配置') }}</h3>

              <div class="grid grid-cols-1 sm:grid-cols-[minmax(0,1fr)_minmax(0,7.5rem)] gap-3.5">
                <div class="flex min-w-0 flex-col gap-1.5">
                  <label for="tunnel-local-ip" class="text-sm font-medium text-zinc-700 dark:text-zinc-300">{{ $t('本地 IP') }}</label>
                  <t-input id="tunnel-local-ip" v-model="form.localIP" />
                </div>
                <div class="flex min-w-0 flex-col gap-1.5">
                  <label for="tunnel-local-port" class="text-sm font-medium text-zinc-700 dark:text-zinc-300">{{ $t('本地端口') }}</label>
                  <t-input id="tunnel-local-port" v-model="form.localPort" />
                </div>
              </div>

              <div v-if="!isWebTunnel" class="flex flex-col gap-1.5">
                <div class="flex items-baseline justify-between gap-2">
                  <label for="tunnel-remote-port" class="text-sm font-medium text-zinc-700 dark:text-zinc-300">{{ $t('远程端口') }}</label>
                  <span v-if="remotePortRange" class="text-xs font-mono text-[var(--td-text-color-secondary)]">
                    {{ $t('允许范围：{0}', [remotePortRange]) }}
                  </span>
                </div>
                <t-input id="tunnel-remote-port" v-model="form.remotePort">
                  <template #suffix>
                    <t-button type="button" variant="text" size="small" @click="generateRandomData">{{ $t('随机') }}</t-button>
                  </template>
                </t-input>
              </div>

              <div v-else class="flex flex-col gap-1.5">
                <label for="tunnel-bind-domain" class="text-sm font-medium text-zinc-700 dark:text-zinc-300">{{ $t('绑定域名') }}</label>
                <div
                  class="flex min-h-9 flex-wrap items-center gap-1.5 rounded-xl border border-black/10 dark:border-zinc-600 bg-white dark:bg-zinc-900 px-2.5 py-1.5 transition-colors focus-within:border-[var(--color-primary)]"
                >
                  <span
                    v-for="domain in form.bindDomains"
                    :key="domain"
                    class="inline-flex max-w-full min-w-0 items-center gap-1 rounded bg-[var(--color-primary-light)] px-2 py-0.5 text-xs font-medium text-[var(--color-primary)]"
                  >
                    <span class="[overflow-wrap:anywhere]">{{ domain }}</span>
                    <button
                      type="button"
                      :aria-label="$t('移除 {0}', [domain])"
                      class="inline-flex size-5 shrink-0 cursor-pointer items-center justify-center rounded border-0 bg-transparent text-[var(--color-primary)] hover:bg-black/5 dark:hover:bg-white/10"
                      @click="removeDomain(domain)"
                    >
                      ×
                    </button>
                  </span>
                  <input
                    id="tunnel-bind-domain"
                    v-model="form.domainDraft"
                    :placeholder="$t('例如 site.example.com')"
                    spellcheck="false"
                    autocomplete="off"
                    autocapitalize="none"
                    autocorrect="off"
                    :aria-invalid="Boolean(domainError)"
                    :aria-describedby="domainError ? 'tunnel-domain-help tunnel-domain-error' : 'tunnel-domain-help'"
                    class="min-h-6 min-w-32 flex-1 border-0 bg-transparent px-0.5 text-sm text-[var(--td-text-color-primary)] outline-none placeholder:text-[var(--td-text-color-placeholder)]"
                    @input="domainError = ''"
                    @keydown.enter="onDomainEnter"
                  />
                  <button
                    type="button"
                    :disabled="!draftDomain"
                    class="ml-auto min-h-6 shrink-0 cursor-pointer rounded border-0 bg-transparent px-1.5 text-xs font-medium text-[var(--color-primary)] hover:bg-[var(--color-primary-light)] disabled:cursor-default disabled:opacity-50"
                    @click="addDomain"
                  >
                    {{ $t('添加') }}
                  </button>
                </div>
                <p id="tunnel-domain-help" class="m-0 text-xs text-[var(--td-text-color-secondary)]">
                  {{ $t('输入后按回车添加，最多 32 个域名。') }}
                </p>
                <p v-if="domainError" id="tunnel-domain-error" role="alert" class="m-0 text-xs text-[var(--color-error)]">
                  {{ domainError }}
                </p>
                <div
                  class="my-0.5 rounded-xl border border-[var(--td-component-border)] bg-[var(--td-bg-color-container)] px-3 py-2.5 text-left text-xs leading-relaxed text-[var(--td-text-color-secondary)]"
                >
                  <template v-if="dnsRecord">
                    <p class="m-0">{{ $t('请为每个绑定域名添加以下解析记录。') }}</p>
                    <dl class="my-1 grid grid-cols-[auto_minmax(0,1fr)] items-baseline gap-x-3 gap-y-0.5">
                      <dt>{{ $t('记录名称') }}</dt>
                      <dd class="m-0 [overflow-wrap:anywhere]">
                        <ul v-if="domainsForDns.length" class="m-0 list-none p-0">
                          <li v-for="name in domainsForDns" :key="name">{{ name }}</li>
                        </ul>
                        <span v-else>{{ $t('您要绑定的域名') }}</span>
                      </dd>
                      <dt>{{ $t('记录类型') }}</dt>
                      <dd class="m-0 font-mono font-semibold text-[var(--td-text-color-primary)]">{{ dnsRecord.type }}</dd>
                      <dt>{{ $t('记录值') }}</dt>
                      <dd class="m-0 flex flex-wrap items-baseline gap-x-2">
                        <code class="min-w-0 [overflow-wrap:anywhere] text-[var(--td-text-color-primary)]">{{
                          dnsRecord.target
                        }}</code>
                        <button
                          type="button"
                          class="min-h-6 min-w-6 shrink-0 cursor-pointer border-0 bg-transparent p-0 text-xs text-[var(--color-primary)] hover:underline"
                          @click="copyDnsTarget"
                        >
                          {{ $t('复制记录值') }}
                        </button>
                        <span class="sr-only" role="status">{{ copyStatus }}</span>
                      </dd>
                    </dl>
                  </template>
                  <p v-else class="m-0">{{ $t('当前无法获取节点的解析地址，请检查节点是否可用。') }}</p>
                  <p v-if="autoTlsEnabled" class="m-0">
                    {{ $t('请使用「仅 DNS」模式，让公网 443 端口直达节点。解析生效后启动隧道，frpc 会按本地服务协议处理证书。') }}
                  </p>
                </div>
                <p
                  v-if="selectedNode?.is_non_mainland !== 1"
                  class="m-0 text-xs text-[var(--td-text-color-secondary)] leading-relaxed"
                >
                  {{ $t('大陆节点建站需提前添加域名白名单。') }}
                </p>
                <p v-else class="m-0 text-xs text-[var(--color-success)] leading-relaxed">
                  {{ $t('非大陆节点建站无需域名白名单。') }}
                </p>
              </div>

              <div v-if="form.type === 'https'" class="border-t border-[var(--td-component-border)] pt-3 flex flex-col gap-1.5">
                <div class="flex items-center justify-between gap-3">
                  <label for="tunnel-auto-tls" class="text-sm font-medium text-zinc-700 dark:text-zinc-300 cursor-pointer">
                    {{ $t('自动申请证书') }}
                  </label>
                  <t-switch id="tunnel-auto-tls" v-model="form.autoTls" class="!w-auto shrink-0" />
                </div>
                <p class="m-0 text-xs text-[var(--td-text-color-secondary)] leading-relaxed">
                  {{ $t('开启即同意') }}
                  <a
                    href="https://letsencrypt.org/repository/"
                    target="_blank"
                    rel="noopener noreferrer"
                    class="text-[var(--color-primary)] underline"
                    >{{ $t('Let\'s Encrypt 服务条款') }}</a
                  >{{ $t('。本地是 HTTP 时自动申请证书，已经提供 HTTPS 时直接使用本地证书。') }}
                </p>
              </div>

              <div class="flex flex-col gap-1.5">
                <span class="text-sm font-medium text-zinc-700 dark:text-zinc-300">{{ $t('加速协议') }}</span>
                <div class="flex flex-col items-start gap-1.5 w-full text-left">
                  <t-radio-group v-model="form.protocol" variant="default-filled">
                    <t-radio-button value="tcp">{{ $t('TCP (默认)') }}</t-radio-button>
                    <t-radio-button value="kcp" :disabled="selectedNode?.kcp_support !== 1">{{ $t('KCP 加速') }}</t-radio-button>
                    <t-radio-button value="wss" :disabled="selectedNode?.wss_support !== 1">{{ $t('WSS 加速') }}</t-radio-button>
                  </t-radio-group>
                  <span class="text-xs text-[var(--td-text-color-secondary)] leading-relaxed">
                    {{ $t('如果不明白请勿修改，若无法连接，请切换回tcp。') }}
                  </span>
                </div>
              </div>
            </section>
          </div>
        </form>
      </div>
    </t-loading>
  </t-dialog>
</template>

<style lang="less" scoped>
</style>

