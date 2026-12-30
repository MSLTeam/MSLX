<script setup lang="ts">
import { t } from '@/i18n';
import { nextTick, onMounted, onUnmounted, ref, watch } from 'vue';
import { HubConnection, HubConnectionBuilder, LogLevel } from '@microsoft/signalr';
import { getHubUrl, getHubOptions } from '@/utils/hub';
import { Terminal } from '@xterm/xterm';
import { FitAddon } from '@xterm/addon-fit';
import c from 'ansi-colors';
import '@xterm/xterm/css/xterm.css';

const props = defineProps<{
  frpId: number;
}>();

const emit = defineEmits<{
  update: [];
}>();

const terminalWrapper = ref<HTMLElement | null>(null);
const terminalBody = ref<HTMLElement | null>(null);

let term: Terminal | null = null;
let fitAddon: FitAddon | null = null;
let resizeObserver: ResizeObserver | null = null;
let themeObserver: MutationObserver | null = null;
let hubConnection: HubConnection | null = null;

// 主题配置
const termThemes = {
  dark: {
    background: 'transparent',
    foreground: '#cccccc',
    cursor: 'transparent',
    selectionBackground: '#264f78',
    black: '#000000',
    red: '#cd3131',
    green: '#0dbc79',
    yellow: '#e5e510',
    blue: '#2472c8',
    magenta: '#bc3fbc',
    cyan: '#11a8cd',
    white: '#e5e5e5',
    brightBlack: '#666666',
    brightRed: '#f14c4c',
    brightGreen: '#23d18b',
    brightYellow: '#f5f543',
    brightBlue: '#3b8eea',
    brightMagenta: '#d670d6',
    brightCyan: '#29b8db',
    brightWhite: '#e5e5e5',
  },
  light: {
    background: 'transparent',
    foreground: '#333333',
    cursor: 'transparent',
    selectionBackground: '#add6ff',
    black: '#000000',
    red: '#cd3131',
    green: '#00bc79',
    yellow: '#9d9d10',
    blue: '#2472c8',
    magenta: '#bc3fbc',
    cyan: '#11a8cd',
    white: '#e5e5e5',
    brightBlack: '#666666',
    brightRed: '#f14c4c',
    brightGreen: '#23d18b',
    brightYellow: '#aeae11',
    brightBlue: '#3b8eea',
    brightMagenta: '#d670d6',
    brightCyan: '#29b8db',
    brightWhite: '#e5e5e5',
  },
};

// 日志染色
c.enabled = true;
const colorizeLog = (log: string): string => {
  if (!log) return '';
  log = log.replace(/^(\d{4}-\d{2}-\d{2}\s\d{2}:\d{2}:\d{2}(\.\d{3})?)/, (match) => c.gray(match));
  log = log.replace(/\[I\]/g, c.green('[I]'));
  log = log.replace(/\[W\]/g, c.yellow('[W]'));
  log = log.replace(/\[E\]/g, c.red('[E]'));
  log = log.replace(/(success)/gi, (match) => c.bold.green(match));
  log = log.replace(/(start|starting)/gi, (match) => c.blue(match));
  log = log.replace(/(failed|error)/gi, (match) => c.bgRed.white(` ${match} `));
  log = log.replace(/(:\d{4,5})/g, (match) => c.cyan(match));
  log = log.replace(/(\[[0-9a-f]{8,}\])/g, (match) => c.magenta(match));
  return log;
};

// 初始化终端
const initTerminal = () => {
  if (!terminalBody.value || !terminalWrapper.value) return;
  if (term) {
    term.clear();
    writeWelcomeMsg();
    return;
  }

  const isDark = document.documentElement.getAttribute('theme-mode') === 'dark';
  term = new Terminal({
    cursorBlink: false,
    cursorStyle: 'bar',
    fontSize: 14,
    fontFamily:
      '"Maple Mono", "Maple Mono CN", "Cascadia Code", Consolas, Menlo, "DejaVu Sans Mono", "Liberation Mono", "Ubuntu Mono", "Noto Sans Mono", monospace',
    lineHeight: 1.4,
    theme: isDark ? termThemes.dark : termThemes.light,
    allowTransparency: true,
    disableStdin: true,
    convertEol: true,
    smoothScrollDuration: 200,
    fastScrollSensitivity: 5,
    scrollback: 3000,
  });

  // 监听 Ctrl+C (Windows/Linux) 或 Cmd+C (Mac) -> 复制文本
  term.attachCustomKeyEventHandler((arg: KeyboardEvent) => {
    if (arg.type === 'keydown' && (arg.ctrlKey || arg.metaKey) && arg.code === 'KeyC') {
      if (term && term.hasSelection()) {
        return false;
      }
    }
    return true;
  });

  fitAddon = new FitAddon();
  term.loadAddon(fitAddon);
  term.open(terminalBody.value);

  const fitTerminal = () => {
    if (terminalBody.value && terminalBody.value.clientWidth > 0 && terminalBody.value.clientHeight > 0) {
      try {
        fitAddon?.fit();
        term?.scrollToBottom();
      } catch (e) {
        console.warn(e);
      }
    }
  };

  resizeObserver = new ResizeObserver(() => window.requestAnimationFrame(fitTerminal));
  resizeObserver.observe(terminalWrapper.value);

  setTimeout(fitTerminal, 100);
  writeWelcomeMsg();
};

const updateTerminalTheme = () => {
  if (!term) return;
  const isDark = document.documentElement.getAttribute('theme-mode') === 'dark';
  term.options.theme = isDark ? termThemes.dark : termThemes.light;
};

const writeWelcomeMsg = () => {
  term?.writeln(t('\u001b[1;34m[System]\u001b[0m 正在初始化Frp控制台 ...'));
  term?.writeln(t('\u001b[1;34m[System]\u001b[0m ID: {0} | 状态: \u001b[32m已就绪！\u001b[0m', [props.frpId]));
};

// SignalR
const stopSignalR = async () => {
  if (hubConnection) {
    try {
      await hubConnection.stop();
      hubConnection = null;
    } catch (e) {
      console.error(e);
    }
  }
};

const startSignalR = async () => {
  await stopSignalR();
  if (!props.frpId) return;

  const hubUrlStr = getHubUrl('/api/hubs/frpLogsHub');
  const hubUrl = new URL(hubUrlStr);

  hubUrl.searchParams.append('tunnelId', String(props.frpId));

  hubConnection = new HubConnectionBuilder()
    .withUrl(hubUrl.toString(), getHubOptions(hubUrl.toString()))
    .configureLogging(LogLevel.Warning)
    .withAutomaticReconnect([0, 2000, 5000, 10000, 30000])
    .build();

  hubConnection.on('ReceiveLog', (message: string) => {
    term?.writeln(colorizeLog(message));
    // 包含MSLX的信息应当检查隧道状态
    if (message.includes('[MSLX]')) {
      setTimeout(() => {
        emit('update');
      }, 2000);
    }
  });

  // 重连
  hubConnection.onreconnecting((error) => {
    term?.writeln(t('\u001b[1;33m[System] 检测到连接中断，正在尝试重连...\u001b[0m'));
    console.warn('SignalR Reconnecting:', error);
  });

  // 重连成功
  hubConnection.onreconnected(async () => {
    term?.writeln(t('\u001b[1;32m[System] 网络已恢复，重新连接日志服务...\u001b[0m'));
    try {
      await hubConnection?.invoke('JoinGroup', props.frpId);
      term?.writeln(t('\u001b[1;32m[System] 日志服务成功重新连接！\u001b[0m'));
    } catch (err: any) {
      term?.writeln(t('\u001b[1;31m[Error] 重新连接日志服务失败: {0}\u001b[0m', [err.message]));
    }
  });

  // 连接彻底关了
  hubConnection.onclose((error) => {
    if (error) {
      term?.writeln(t('\u001b[1;31m[System] 日志服务连接已断开: {0}\u001b[0m', [error.message]));
      term?.writeln(t('\u001b[1;31m[System] 请刷新页面或检查网络连接。\u001b[0m'));
    }
  });

  try {
    await hubConnection.start();
    term?.writeln(t('\u001b[1;32m[System] 成功连接到Frpc日志服务\u001b[0m'));
    await hubConnection.invoke('JoinGroup', props.frpId);
  } catch (err: any) {
    term?.writeln(t('\u001b[1;31m[Error] 连接失败: {0}\u001b[0m', [err.message]));
  }
};

// 公开方法
const writeln = (msg: string) => term?.writeln(msg);
const clear = () => {
  term?.clear();
  writeWelcomeMsg();
};

// 移动端下触控滚动逻辑
let touchStartY = 0;

const handleTouchStart = (e: TouchEvent) => {
  touchStartY = e.touches[0].clientY;
};

const handleTouchMove = (e: TouchEvent) => {
  if (!term) return;

  const touchCurrentY = e.touches[0].clientY;
  const deltaY = touchStartY - touchCurrentY;

  const lineHeight = 19.6;
  const linesToScroll = Math.trunc(deltaY / lineHeight);

  if (Math.abs(linesToScroll) >= 1) {
    term.scrollLines(linesToScroll);
    touchStartY = touchCurrentY + (deltaY % lineHeight);
  }
};

defineExpose({ writeln, clear });

// 监听 ID 变化重连
watch(
  () => props.frpId,
  async (newVal) => {
    if (newVal) {
      initTerminal();
      await startSignalR();
    }
  },
);

onMounted(async () => {
  await nextTick();
  initTerminal();

  themeObserver = new MutationObserver(updateTerminalTheme);
  themeObserver.observe(document.documentElement, { attributes: true, attributeFilter: ['theme-mode'] });

  if (props.frpId) await startSignalR();
});

onUnmounted(async () => {
  themeObserver?.disconnect();
  await stopSignalR();
  term?.dispose();
  resizeObserver?.disconnect();
});
</script>
<template>
  <div
    ref="terminalWrapper"
    class="terminal-wrapper flex-1 flex flex-col bg-[var(--td-bg-color-container)]/80 border border-[var(--td-component-border)] rounded-xl overflow-hidden shadow-sm relative w-full h-full"
  >
    <div
      class="h-[38px] shrink-0 bg-transparent border-b border-[var(--td-component-border)] flex items-center px-4 relative z-10"
    >
      <div class="flex gap-1.5 mr-4">
        <span class="w-2.5 h-2.5 rounded-full bg-[#ff5f56]"></span>
        <span class="w-2.5 h-2.5 rounded-full bg-[#ffbd2e]"></span>
        <span class="w-2.5 h-2.5 rounded-full bg-[#27c93f]"></span>
      </div>
      <div class="text-[var(--td-text-color-secondary)] text-xs font-mono">{{ $t('MSLX - Frp 控制台 | {0}', [frpId]) }}</div>
    </div>

    <div
      ref="terminalBody"
      class="absolute top-[38px] bottom-[50px] left-0 right-0 py-1.5 pl-2.5 z-[1] terminal-body-container"
      @touchstart="handleTouchStart"
      @touchmove.prevent="handleTouchMove"
    ></div>
  </div>
</template>

<style scoped lang="less">
@import '@/style/scrollbar.less';
@reference "@/style/tailwind/index.css";

.terminal-body-container {
  :deep(.xterm),
  :deep(.xterm-viewport),
  :deep(.xterm-screen),
  :deep(.xterm-scrollable-element) {
    background-color: transparent !important;
    touch-action: none;
  }

  :deep(.xterm-viewport) {
    overflow-y: hidden !important;
  }

  :deep(.xterm-scrollable-element) {
    overflow-y: auto !important;
    .scrollbar-mixin();

    &::-webkit-scrollbar {
      width: 12px !important;
      background-color: transparent;
    }
    &::-webkit-scrollbar-thumb {
      background-clip: content-box;
      border: 3px solid transparent;
      border-radius: 10px;
      background-color: #d4d4d8; /* zinc-300 */
    }
    :global(html[theme-mode='dark']) &::-webkit-scrollbar-thumb,
    :global(html.dark) &::-webkit-scrollbar-thumb {
      background-color: #52525b; /* zinc-600 */
    }
    &::-webkit-scrollbar-thumb:hover {
      border-width: 2px;
    }
  }
}
</style>
