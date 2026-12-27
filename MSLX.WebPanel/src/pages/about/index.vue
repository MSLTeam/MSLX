<script setup lang="ts">
import { t } from '@/i18n';
import { computed, onMounted, ref } from 'vue';
import {
  CheckCircleIcon,
  CodeIcon,
  GitCommitIcon,
  HeartIcon,
  HistoryIcon,
  TimeIcon,
  UserCircleIcon,
} from 'tdesign-icons-vue-next';
import { MessagePlugin } from 'tdesign-vue-next';

import type { BuildInfoModel } from '@/api/model/buildInfo';
import { getBuildInfo } from '@/api/buildInfo';
import { UpdateLogDetailModel } from '@/api/mslapi/model/updateLog';
import { getMSLXUpdateLog } from '@/api/mslapi/updateLog';
import HurryUpppppppp from '@/components/HurryUpppppppp.vue';

const developers = [
  {
    name: 'xiaoyu',
    role: 'Core Developer',
    avatar: 'https://q.qlogo.cn/headimg_dl?dst_uin=1791123970&spec=640&img_type=jpg',
    desc: t('核心开发者'),
  },
  {
    name: 'Weheal',
    role: 'Core Developer',
    avatar: 'https://q.qlogo.cn/headimg_dl?dst_uin=2035582067&spec=640&img_type=jpg',
    desc: t('核心开发者'),
  },
];

const contributors = [
  {
    name: 'CoZooo',
    role: 'Contributors',
    avatar: 'https://hk-gh.mslmc.cn/https://avatars.githubusercontent.com/u/57851661?v=4',
    desc: t('做了macos下的一大堆支持'),
  },
  {
    name: 'chaoji233',
    role: 'Contributors',
    avatar: 'https://hk-gh.mslmc.cn/https://avatars.githubusercontent.com/u/126066634?s=80&v=4',
    desc: t('优化了一些功能，重构了Chmlfrp部分'),
  },
  {
    name: 'Hongbro886',
    role: 'Contributors',
    avatar: 'https://hk-gh.mslmc.cn/https://avatars.githubusercontent.com/u/185684679?s=80&v=4',
    desc: t('修了一些bug'),
  },
  {
    name: 'alright-qwq',
    role: 'Contributors',
    avatar: 'https://hk-gh.mslmc.cn/https://avatars.githubusercontent.com/u/151932943?s=48&v=4',
    desc: t('完成对MCDR的适配'),
  },
  {
    name: 'LegendarySHT',
    role: 'Contributors',
    avatar: 'https://hk-gh.mslmc.cn/https://avatars.githubusercontent.com/u/198100090?s=80&v=4',
    desc: t('优化了地图渲染功能'),
  },
];

const testers = [
  {
    name: 'GuHanDuRen',
    role: 'Alpha Tester',
    avatar: 'https://q.qlogo.cn/headimg_dl?dst_uin=2778318425&spec=640&img_type=jpg',
    desc: t('最早期内部功能测试'),
  },
  {
    name: '邱息',
    role: 'Beta Tester',
    avatar: 'https://q.qlogo.cn/headimg_dl?dst_uin=3687624214&spec=640&img_type=jpg',
    desc: t('提供了宝贵的建议'),
  },
  {
    name: 'Nebula琳',
    role: 'Beta Tester',
    avatar: 'https://q.qlogo.cn/headimg_dl?dst_uin=3770298358&spec=640&img_type=jpg',
    desc: t('提供了宝贵的建议'),
  },
  {
    name: t('MSLX Beta 群友们'),
    role: 'Members',
    avatar: 'https://p.qlogo.cn/gh/839645854/839645854/0',
    desc: t('感谢各位内测群的群友们！'),
  },
];

const loading = ref(true);
const buildInfo = ref<BuildInfoModel | null>(null);

// 更新日志的状态
const logLoading = ref(true);
const updateLogs = ref<UpdateLogDetailModel[]>([]);

const fetchBuildInfo = async () => {
  try {
    loading.value = true;
    buildInfo.value = await getBuildInfo();
  } catch (e) {
    console.error(e);
    if (process.env.NODE_ENV !== 'development') {
      MessagePlugin.warning(t('无法加载构建信息'));
    }
  } finally {
    loading.value = false;
  }
};

// 获取更新日志的方法
const fetchUpdateLogs = async () => {
  try {
    logLoading.value = true;
    const res = await getMSLXUpdateLog();
    if (res) {
      updateLogs.value = res as unknown as UpdateLogDetailModel[];
    }
  } catch (e) {
    console.error('获取更新日志失败:', e);
  } finally {
    logLoading.value = false;
  }
};

interface GoldSponsor {
  name: string;
  avatar: string;
  amount: number;
  time: number;
  source?: string;
  slogan?: string;
}

interface NormalSponsor {
  name: string;
  avatar: string;
  amount: number;
  time: number;
  source?: string;
}

interface SponsorItem {
  name: string;
  avatar: string;
  amount: number;
  time: number;
  source?: string;
  slogan?: string;
  isGold: boolean;
}

const sponsorsLoading = ref(true);
const goldSponsors = ref<GoldSponsor[]>([]);
const normalSponsors = ref<NormalSponsor[]>([]);

const allSponsors = computed<SponsorItem[]>(() => {
  return [
    ...goldSponsors.value.map((s) => ({ ...s, isGold: true })),
    ...normalSponsors.value.map((s) => ({ ...s, isGold: false })),
  ];
});

const defaultSponsorAvatar = 'https://pic1.afdiancdn.com/default/avatar.png';
const failedAvatarMap = ref<Record<string, boolean>>({});

const resolveSponsorAvatar = (sponsor: SponsorItem) => {
  if (failedAvatarMap.value[sponsor.name] || !sponsor.avatar) {
    return defaultSponsorAvatar;
  }
  return sponsor.avatar;
};

const handleSponsorAvatarError = (sponsor: SponsorItem) => {
  failedAvatarMap.value[sponsor.name] = true;
};

const fetchSponsors = async () => {
  try {
    sponsorsLoading.value = true;
    const res = await fetch('https://user.mslmc.net/api/sponsor/public');
    if (!res.ok) throw new Error(`HTTP ${res.status}`);
    const json = await res.json();
    if (json.code === 200 && json.data) {
      goldSponsors.value = Array.isArray(json.data.goldSponsors) ? json.data.goldSponsors : [];
      normalSponsors.value = Array.isArray(json.data.normalSponsors) ? json.data.normalSponsors : [];
    }
  } catch (err) {
    console.error('获取赞助名单失败:', err);
  } finally {
    sponsorsLoading.value = false;
  }
};

const dependenciesList = computed(() => {
  if (!buildInfo.value?.dependencies) return [];
  return Object.entries(buildInfo.value.dependencies).map(([k, v]) => ({ name: k, version: v }));
});

onMounted(() => {
  fetchBuildInfo();
  fetchUpdateLogs();
  fetchSponsors();
});
</script>
<template>
  <div class="mx-auto flex flex-col gap-6 text-[var(--td-text-color-primary)] pb-5">
    <div
      class="design-card flex flex-col sm:flex-row sm:items-center justify-between gap-4 p-5 bg-[var(--td-bg-color-container)]/80 rounded-2xl border border-[var(--td-component-border)] shadow-sm text-left"
    >
      <div class="flex flex-col gap-1 items-start">
        <h2 class="text-lg font-bold tracking-tight text-[var(--td-text-color-primary)] m-0">{{ $t('关于与更新日志') }}</h2>
        <p class="text-sm text-[var(--td-text-color-secondary)] m-0">
          {{ $t('了解 MSLX 的前世今生、幕后团队以及系统构建与更新信息') }}
        </p>
      </div>

      <div class="flex items-center gap-3">
        <img src="@/assets/logo.png" width="48px" alt="logo" />
      </div>
    </div>

    <div class="relative min-h-[400px]">
      <div class="flex flex-col gap-5">
        <div
          class="design-card list-item-anim flex flex-col bg-[var(--td-bg-color-container)]/80 rounded-2xl border border-[var(--td-component-border)] shadow-sm p-6"
          style="animation-delay: 0s"
        >
          <div
            class="mb-5 pb-4 border-b border-dashed border-zinc-200/70 dark:border-zinc-700/60 flex items-center justify-between"
          >
            <div class="flex items-center gap-3">
              <div
                class="w-1.5 h-6 bg-[var(--color-primary)] rounded-full shadow-[0_0_8px_var(--color-primary-light)] opacity-90"
              ></div>
              <div class="flex flex-col">
                <h2 class="text-lg font-bold text-[var(--td-text-color-primary)] m-0 leading-none">{{ $t('关于 MSLX') }}</h2>
                <span class="text-xs text-[var(--td-text-color-secondary)] mt-1.5 font-medium"
                  >{{ $t('全新一代跨平台开服工具') }}</span
                >
              </div>
            </div>
          </div>

          <div
            class="bg-zinc-50/80 dark:bg-zinc-800/50 p-5 rounded-xl border border-[var(--td-component-border)] text-sm leading-relaxed text-zinc-700 dark:text-zinc-300 shadow-sm transition-colors hover:bg-white dark:hover:bg-zinc-800"
          >
            <p class="mb-3">
              <strong class="text-[var(--color-primary)] font-extrabold tracking-wide">MSLX</strong> {{ $t('是由') }}
              <strong class="text-[var(--td-text-color-primary)] font-bold">{{ $t('MSL 原班团队 MSLTeam') }}</strong>
              {{ $t('倾力打造的全新一代开服工具。 基于') }}
              <span
                class="inline-flex items-center px-1.5 py-0.5 rounded-md bg-[#512bd4]/10 text-[#512bd4] dark:text-[#a084fb] font-bold text-xs mx-1"
                >.NET Core 10.0</span
              >
              {{ $t('环境。') }}
            </p>
            <p class="m-0">
              {{ $t('它传承了 MSL 经典的 UI 设计语言，旨在让操作零门槛——无论是老用户还是新伙伴，都能即刻上手，极速部署您的 MC 服务器。 MSLX 不仅') }} <strong class="text-[var(--color-primary)] font-bold">{{ $t('完美支持跨平台') }}</strong> {{ $t('(Windows / macOS / Linux) 运行，相比前代，更引入了强大的') }}
              <strong class="text-[var(--color-primary)] font-bold">{{ $t('远程访问') }}</strong> {{ $t('功能，让管理更自由。') }}
            </p>
          </div>
        </div>

        <div
          class="design-card list-item-anim flex flex-col bg-[var(--td-bg-color-container)]/80 rounded-2xl border border-[var(--td-component-border)] shadow-sm p-6"
          style="animation-delay: 0.05s"
        >
          <div class="mb-5 pb-4 border-b border-dashed border-zinc-200/70 dark:border-zinc-700/60 flex items-center">
            <div class="flex items-center gap-3">
              <div
                class="w-1.5 h-6 bg-[var(--color-primary)] rounded-full shadow-[0_0_8px_var(--color-primary-light)] opacity-90"
              ></div>
              <div class="flex flex-col">
                <h2 class="text-lg font-bold text-[var(--td-text-color-primary)] m-0 leading-none">{{ $t('开发团队') }}</h2>
                <span class="text-xs text-[var(--td-text-color-secondary)] mt-1.5 font-medium"
                  >{{ $t('感谢以下开发者对本项目的杰出贡献') }}</span
                >
              </div>
            </div>
          </div>

          <div class="grid grid-cols-1 sm:grid-cols-2 xl:grid-cols-3 2xl:grid-cols-4 gap-4">
            <div
              v-for="dev in developers"
              :key="dev.name"
              class="design-card group flex items-center bg-[var(--td-bg-color-container)]/80 p-4 rounded-xl border border-[var(--td-component-border)] transition-all duration-300 hover:-translate-y-1 hover:shadow-md hover:border-[var(--color-primary)]/50 h-full min-h-[88px]"
            >
              <t-avatar
                :image="dev.avatar"
                size="56px"
                shape="circle"
                class="shrink-0 ring-2 ring-white dark:ring-zinc-700 shadow-sm transition-transform group-hover:scale-105"
              />
              <div class="ml-4 flex-1 min-w-0">
                <div class="font-bold text-base text-[var(--td-text-color-primary)] truncate">{{ dev.name }}</div>
                <div
                  class="text-[10px] font-extrabold px-2 py-0.5 rounded bg-[var(--color-primary)]/10 text-[var(--color-primary)] inline-block mt-0.5 mb-1 tracking-wider uppercase whitespace-nowrap"
                >
                  {{ dev.role }}
                </div>
                <div class="text-xs text-[var(--td-text-color-secondary)] truncate font-medium" :title="dev.desc">
                  {{ dev.desc }}
                </div>
              </div>
            </div>
          </div>
        </div>

        <div
          class="design-card list-item-anim flex flex-col bg-[var(--td-bg-color-container)]/80 rounded-2xl border border-[var(--td-component-border)] shadow-sm p-6"
          style="animation-delay: 0.05s"
        >
          <div class="mb-5 pb-4 border-b border-dashed border-zinc-200/70 dark:border-zinc-700/60 flex items-center">
            <div class="flex items-center gap-3">
              <div
                class="w-1.5 h-6 bg-[var(--color-primary)] rounded-full shadow-[0_0_8px_var(--color-primary-light)] opacity-90"
              ></div>
              <div class="flex flex-col">
                <h2 class="text-lg font-bold text-[var(--td-text-color-primary)] m-0 leading-none">{{ $t('贡献者') }}</h2>
                <span class="text-xs text-[var(--td-text-color-secondary)] mt-1.5 font-medium"
                  >{{ $t('感谢以下贡献者对项目的支持～') }}</span
                >
              </div>
            </div>
          </div>

          <div class="grid grid-cols-1 sm:grid-cols-2 xl:grid-cols-3 2xl:grid-cols-4 gap-4">
            <div
              v-for="dev in contributors"
              :key="dev.name"
              class="design-card group flex items-center bg-[var(--td-bg-color-container)]/80 p-4 rounded-xl border border-[var(--td-component-border)] transition-all duration-300 hover:-translate-y-1 hover:shadow-md hover:border-[var(--color-primary)]/50 h-full min-h-[88px]"
            >
              <t-avatar
                :image="dev.avatar"
                size="56px"
                shape="circle"
                class="shrink-0 ring-2 ring-white dark:ring-zinc-700 shadow-sm transition-transform group-hover:scale-105"
              />
              <div class="ml-4 flex-1 min-w-0">
                <div class="font-bold text-base text-[var(--td-text-color-primary)] truncate">{{ dev.name }}</div>
                <div
                  class="text-[10px] font-extrabold px-2 py-0.5 rounded bg-[var(--color-primary)]/10 text-[var(--color-primary)] inline-block mt-0.5 mb-1 tracking-wider uppercase whitespace-nowrap"
                >
                  {{ dev.role }}
                </div>
                <div class="text-xs text-[var(--td-text-color-secondary)] truncate font-medium" :title="dev.desc">
                  {{ dev.desc }}
                </div>
              </div>
            </div>
          </div>
        </div>

        <div
          class="design-card list-item-anim flex flex-col bg-[var(--td-bg-color-container)]/80 rounded-2xl border border-[var(--td-component-border)] shadow-sm p-6"
          style="animation-delay: 0.08s"
        >
          <div
            class="mb-5 pb-4 border-b border-dashed border-zinc-200/70 dark:border-zinc-700/60 flex flex-col sm:flex-row sm:items-center justify-between gap-4"
          >
            <div class="flex items-center gap-3">
              <div
                class="w-1.5 h-6 bg-[#f59e0b] rounded-full shadow-[0_0_8px_rgba(245,158,11,0.5)] opacity-90"
              ></div>
              <div class="flex flex-col">
                <h2 class="text-lg font-bold text-[var(--td-text-color-primary)] m-0 leading-none">{{ $t('特别赞助与鸣谢') }}</h2>
                <span class="text-xs text-[var(--td-text-color-secondary)] mt-1.5 font-medium"
                  >{{ $t('感谢所有支持 MSLX 开源项目发展的赞助者') }}</span
                >
              </div>
            </div>

            <div class="flex items-center gap-3">
              <t-loading v-if="sponsorsLoading" size="small" />
              <t-button
                theme="primary"
                variant="outline"
                shape="round"
                size="small"
                href="https://afdian.com/a/mslteam"
                target="_blank"
                class="!font-medium"
              >
                <template #icon><heart-icon /></template>
                {{ $t('前往爱发电赞助') }}
              </t-button>
            </div>
          </div>

          <div v-if="allSponsors.length > 0" class="grid grid-cols-1 sm:grid-cols-2 xl:grid-cols-3 2xl:grid-cols-4 gap-4">
            <div
              v-for="sponsor in allSponsors"
              :key="sponsor.name"
              class="design-card group flex items-center p-4 rounded-xl border bg-[var(--td-bg-color-container)]/80 transition-all duration-300 hover:-translate-y-1 hover:shadow-md h-full min-h-[88px]"
              :class="[
                sponsor.isGold
                  ? 'gold-sponsor-card ring-1 ring-amber-500/35 hover:ring-amber-500/60 shadow-[0_0_12px_rgba(245,158,11,0.08)]'
                  : 'border-[var(--td-component-border)] hover:border-[var(--color-primary)]/50'
              ]"
            >
              <t-avatar
                :image="resolveSponsorAvatar(sponsor)"
                size="56px"
                shape="circle"
                class="shrink-0 transition-transform group-hover:scale-105"
                :class="[
                  sponsor.isGold
                    ? 'ring-2 ring-amber-500/70 shadow-[0_0_8px_rgba(245,158,11,0.3)]'
                    : 'ring-2 ring-white dark:ring-zinc-700 shadow-sm'
                ]"
                @error="() => handleSponsorAvatarError(sponsor)"
              />

              <div class="ml-4 flex-1 min-w-0">
                <div class="flex items-center justify-between gap-2 min-w-0">
                  <div class="flex items-center gap-1.5 min-w-0 flex-1">
                    <svg
                      v-if="sponsor.isGold"
                      class="w-4 h-4 text-amber-500 shrink-0"
                      viewBox="0 0 24 24"
                      fill="currentColor"
                    >
                      <path d="M5 16L3 5l5.5 5L12 4l3.5 6L21 5l-2 11H5zm14 3c0 .6-.4 1-1 1H6c-.6 0-1-.4-1-1v-1h14v1z"/>
                    </svg>
                    <span :title="sponsor.name" class="font-bold text-base text-[var(--td-text-color-primary)] truncate">
                      {{ sponsor.name }}
                    </span>
                  </div>
                  <span
                    class="text-[11px] font-mono font-bold px-1.5 py-0.5 rounded shrink-0 whitespace-nowrap"
                    :class="[
                      sponsor.isGold
                        ? 'bg-amber-500/15 text-amber-600 dark:text-amber-400 border border-amber-500/30'
                        : 'bg-[var(--color-primary)]/10 text-[var(--color-primary)] border border-[var(--color-primary)]/20'
                    ]"
                  >
                    ¥{{ sponsor.amount }}
                  </span>
                </div>

                <div
                  class="text-[10px] font-extrabold px-2 py-0.5 rounded inline-block mt-1 mb-1 tracking-wider uppercase whitespace-nowrap"
                  :class="[
                    sponsor.isGold
                      ? 'bg-amber-500/15 text-amber-600 dark:text-amber-400'
                      : 'bg-[var(--color-primary)]/10 text-[var(--color-primary)]'
                  ]"
                >
                  {{ sponsor.isGold ? $t('金牌赞助者') : $t('赞助者') }}
                </div>

                <div
                  v-if="sponsor.slogan"
                  class="text-xs text-[var(--td-text-color-secondary)] truncate font-medium italic mt-0.5"
                  :title="sponsor.slogan"
                >
                  “{{ sponsor.slogan }}”
                </div>
              </div>
            </div>
          </div>

          <div v-else-if="!sponsorsLoading" class="flex justify-center items-center py-8">
            <span
              class="design-card text-sm font-medium text-[var(--td-text-color-secondary)] bg-[var(--td-bg-color-container)]/80 px-4 py-2 rounded-full border border-[var(--td-component-border)]"
            >
              {{ $t('暂无赞助记录，欢迎成为第一位赞助者') }}
            </span>
          </div>
        </div>

        <div
          class="design-card list-item-anim flex flex-col bg-[var(--td-bg-color-container)]/80 rounded-2xl border border-[var(--td-component-border)] shadow-sm p-6"
          style="animation-delay: 0.1s"
        >
          <div class="mb-5 pb-4 border-b border-dashed border-zinc-200/70 dark:border-zinc-700/60 flex items-center">
            <div class="flex items-center gap-3">
              <div
                class="w-1.5 h-6 bg-[var(--color-warning)] rounded-full shadow-[0_0_8px_var(--color-warning)] opacity-90"
              ></div>
              <div class="flex flex-col">
                <h2 class="text-lg font-bold text-[var(--td-text-color-primary)] m-0 leading-none">{{ $t('催更？') }}</h2>
                <span class="text-xs text-[var(--td-text-color-secondary)] mt-1.5 font-medium"
                  >{{ $t('请点击下方按钮......') }}</span
                >
              </div>
            </div>
          </div>
          <hurry-upppppppp />
        </div>

        <div
          class="design-card list-item-anim flex flex-col bg-[var(--td-bg-color-container)]/80 rounded-2xl border border-[var(--td-component-border)] shadow-sm p-6"
          style="animation-delay: 0.15s"
        >
          <div class="mb-5 pb-4 border-b border-dashed border-zinc-200/70 dark:border-zinc-700/60 flex items-center">
            <div class="flex items-center gap-3">
              <div
                class="w-1.5 h-6 bg-[var(--color-success)] rounded-full shadow-[0_0_8px_var(--color-success)] opacity-90"
              ></div>
              <div class="flex flex-col">
                <h2 class="text-lg font-bold text-[var(--td-text-color-primary)] m-0 leading-none">{{ $t('鸣谢') }}</h2>
                <span class="text-xs text-[var(--td-text-color-secondary)] mt-1.5 font-medium"
                  >{{ $t('特别感谢参与内测并提供宝贵反馈的伙伴们') }}</span
                >
              </div>
            </div>
          </div>

          <div class="grid grid-cols-1 sm:grid-cols-2 xl:grid-cols-3 2xl:grid-cols-4 gap-4">
            <div
              v-for="tester in testers"
              :key="tester.name"
              class="design-card group flex items-center bg-[var(--td-bg-color-container)]/80 p-4 rounded-xl border border-[var(--td-component-border)] transition-all duration-300 hover:-translate-y-1 hover:shadow-md hover:border-[var(--color-success)]/50 h-full min-h-[88px]"
            >
              <t-avatar
                :image="tester.avatar"
                size="56px"
                shape="circle"
                class="shrink-0 ring-2 ring-white dark:ring-zinc-700 shadow-sm transition-transform group-hover:scale-105"
              />
              <div class="ml-4 flex-1 min-w-0">
                <div class="font-bold text-base text-[var(--td-text-color-primary)] truncate">{{ tester.name }}</div>
                <div
                  class="text-[10px] font-extrabold px-2 py-0.5 rounded bg-[var(--color-success)]/10 text-[var(--color-success)] inline-block mt-0.5 mb-1 tracking-wider uppercase whitespace-nowrap"
                >
                  {{ tester.role }}
                </div>
                <div class="text-xs text-[var(--td-text-color-secondary)] truncate font-medium" :title="tester.desc">
                  {{ tester.desc }}
                </div>
              </div>
            </div>
          </div>
        </div>

        <div
          class="design-card list-item-anim flex flex-col bg-[var(--td-bg-color-container)]/80 rounded-2xl border border-[var(--td-component-border)] shadow-sm p-6"
          style="animation-delay: 0.2s"
        >
          <div
            class="mb-5 pb-4 border-b border-dashed border-zinc-200/70 dark:border-zinc-700/60 flex items-center justify-between"
          >
            <div class="flex items-center gap-3">
              <div
                class="w-1.5 h-6 bg-[var(--color-primary)] rounded-full shadow-[0_0_8px_var(--color-primary-light)] opacity-90"
              ></div>
              <div class="flex flex-col">
                <h2 class="text-lg font-bold text-[var(--td-text-color-primary)] m-0 leading-none">{{ $t('更新日志') }}</h2>
                <span class="text-xs text-[var(--td-text-color-secondary)] mt-1.5 font-medium"
                  >{{ $t('查看 MSLX 历史版本的所有改动记录') }}</span
                >
              </div>
            </div>
            <t-loading v-if="logLoading" size="small" />
          </div>

          <div v-if="updateLogs.length > 0" class="max-h-[400px] overflow-y-auto custom-scrollbar pr-2">
            <t-timeline>
              <t-timeline-item v-for="(log, index) in updateLogs" :key="index" dot-color="primary">
                <div
                  class="bg-zinc-50/80 dark:bg-zinc-800/50 p-4 rounded-xl border border-[var(--td-component-border)] ml-1 transition-colors hover:bg-white dark:hover:bg-zinc-800"
                >
                  <div class="flex items-center gap-3 mb-2">
                    <span
                      class="inline-flex items-center px-2 py-0.5 rounded-md bg-[var(--color-primary)]/10 text-[var(--color-primary)] font-extrabold text-xs tracking-wider border border-[var(--color-primary)]/20"
                    >
                      {{ log.version }}
                    </span>
                    <div
                      class="flex items-center gap-1 text-xs text-[var(--td-text-color-secondary)] font-mono font-medium"
                    >
                      <time-icon size="14px" />
                      {{ log.time }}
                    </div>
                  </div>
                  <div class="text-sm text-zinc-700 dark:text-zinc-300 whitespace-pre-wrap leading-relaxed">
                    {{ log.changes }}
                  </div>
                </div>
              </t-timeline-item>
            </t-timeline>
          </div>
          <div v-else-if="!logLoading" class="flex justify-center items-center py-10">
            <span
              class="text-sm font-medium text-[var(--td-text-color-secondary)] bg-zinc-50 dark:bg-zinc-800/50 px-4 py-2 rounded-full border border-[var(--td-component-border)]"
              >{{ $t('暂无更新日志') }}</span
            >
          </div>
        </div>

        <div
          class="design-card list-item-anim flex flex-col bg-[var(--td-bg-color-container)]/80 rounded-2xl border border-[var(--td-component-border)] shadow-sm p-6"
          style="animation-delay: 0.25s"
        >
          <div
            class="mb-5 pb-4 border-b border-dashed border-zinc-200/70 dark:border-zinc-700/60 flex flex-col sm:flex-row sm:items-center justify-between gap-4"
          >
            <div class="flex items-center gap-3">
              <div
                class="w-1.5 h-6 bg-[var(--color-primary)] rounded-full shadow-[0_0_8px_var(--color-primary-light)] opacity-90"
              ></div>
              <div class="flex flex-col">
                <h2 class="text-lg font-bold text-[var(--td-text-color-primary)] m-0 leading-none">{{ $t('构建信息') }}</h2>
                <span class="text-xs text-[var(--td-text-color-secondary)] mt-1.5 font-medium"
                  >{{ $t('系统底层的实时编译数据与核心依赖版本') }}</span
                >
              </div>
            </div>

            <div class="flex items-center gap-3">
              <t-loading v-if="loading" size="small" />
              <t-tag v-if="buildInfo" theme="success" variant="light" shape="round" class="!px-3 !font-medium">
                <template #icon><check-circle-icon /></template>
                {{ $t('构建成功') }}
              </t-tag>
            </div>
          </div>

          <template v-if="buildInfo">
            <div class="grid grid-cols-1 sm:grid-cols-2 lg:grid-cols-4 gap-4 mb-6">
              <div
                class="bg-zinc-50/80 dark:bg-zinc-800/50 p-4 rounded-xl border border-[var(--td-component-border)] flex flex-col justify-center transition-colors hover:bg-white dark:hover:bg-zinc-800"
              >
                <div class="text-xs text-[var(--td-text-color-secondary)] mb-1.5 font-medium">{{ $t('当前版本') }}</div>
                <div class="text-xl font-extrabold text-[var(--color-primary)] tracking-tight">
                  {{ buildInfo.version }}
                </div>
              </div>
              <div
                class="bg-zinc-50/80 dark:bg-zinc-800/50 p-4 rounded-xl border border-[var(--td-component-border)] flex flex-col justify-center transition-colors hover:bg-white dark:hover:bg-zinc-800"
              >
                <div class="text-xs text-[var(--td-text-color-secondary)] mb-1.5 font-medium">{{ $t('构建时间') }}</div>
                <div class="text-sm font-bold text-[var(--td-text-color-primary)] flex items-center gap-1.5">
                  <time-icon class="opacity-70 text-[var(--color-primary)]" /> {{ buildInfo.buildTime }}
                </div>
              </div>
              <div
                class="bg-zinc-50/80 dark:bg-zinc-800/50 p-4 rounded-xl border border-[var(--td-component-border)] flex flex-col justify-center transition-colors hover:bg-white dark:hover:bg-zinc-800"
                :title="buildInfo.commitMsg"
              >
                <div class="text-xs text-[var(--td-text-color-secondary)] mb-1.5 font-medium">{{ $t('最新提交') }}</div>
                <div class="text-sm font-mono font-bold text-[var(--td-text-color-primary)] flex items-center gap-1.5">
                  <git-commit-icon class="opacity-70 text-[var(--color-primary)]" />
                  {{ buildInfo.commitId.substring(0, 7) }}
                </div>
                <div class="text-[11px] text-[var(--td-text-color-secondary)] mt-1 truncate font-medium">
                  by {{ buildInfo.commitAuthor }}
                </div>
              </div>
              <div
                class="bg-zinc-50/80 dark:bg-zinc-800/50 p-4 rounded-xl border border-[var(--td-component-border)] flex flex-col justify-center transition-colors hover:bg-white dark:hover:bg-zinc-800"
              >
                <div class="text-xs text-[var(--td-text-color-secondary)] mb-1.5 font-medium">{{ $t('核心框架') }}</div>
                <div class="text-sm font-bold flex items-center gap-3">
                  <span class="text-[#512bd4] dark:text-[#a084fb]">.NET 10.0</span>
                  <span class="w-[1px] h-3 bg-zinc-300 dark:bg-zinc-600"></span>
                  <span class="text-[#42b883] dark:text-[#42b883]">Vue 3.x</span>
                </div>
              </div>
            </div>

            <div class="border-t border-dashed border-zinc-200/70 dark:border-zinc-700/60 pt-4">
              <t-collapse :borderless="true">
                <t-collapse-panel value="history">
                  <template #header>
                    <div
                      class="flex items-center gap-2 font-bold text-sm text-zinc-700 dark:text-zinc-300 bg-zinc-50/80 dark:bg-zinc-800/50 p-3 px-4 rounded-xl border border-[var(--td-component-border)] hover:bg-zinc-100 dark:hover:bg-zinc-800 transition-colors"
                    >
                      <history-icon class="opacity-80" /> {{ $t('提交日志 (Commit History)') }}
                    </div>
                  </template>
                  <div class="max-h-[300px] overflow-y-auto custom-scrollbar mt-3 pl-1 pr-2">
                    <t-timeline>
                      <t-timeline-item v-for="item in buildInfo.history" :key="item.commitId" dot-color="primary">
                        <div
                          class="bg-zinc-50/50 dark:bg-zinc-800/30 p-3.5 rounded-xl border border-[var(--td-component-border)] ml-1 transition-colors hover:bg-white dark:hover:bg-zinc-800"
                        >
                          <div class="text-[11px] text-[var(--td-text-color-secondary)] font-mono mb-1.5 font-medium">
                            {{ item.commitTime }}
                          </div>
                          <div class="text-sm text-[var(--td-text-color-primary)] font-medium mb-3 leading-snug">
                            {{ item.commitMsg }}
                          </div>
                          <div class="flex items-center gap-2">
                            <span
                              class="inline-flex items-center gap-1 text-[11px] font-bold bg-zinc-200/50 dark:bg-zinc-700/50 text-zinc-600 dark:text-zinc-300 px-2 py-0.5 rounded"
                            >
                              <user-circle-icon size="12px" /> {{ item.commitAuthor }}
                            </span>
                            <span
                              class="text-[11px] font-mono font-medium text-[var(--td-text-color-secondary)] bg-zinc-100 dark:bg-zinc-900 px-1.5 py-0.5 rounded border border-[var(--td-component-border)]"
                              >#{{ item.commitId.substring(0, 7) }}</span
                            >
                          </div>
                        </div>
                      </t-timeline-item>
                    </t-timeline>
                  </div>
                </t-collapse-panel>

                <t-collapse-panel value="dependencies">
                  <template #header>
                    <div
                      class="flex items-center gap-2 font-bold text-sm text-zinc-700 dark:text-zinc-300 bg-zinc-50/80 dark:bg-zinc-800/50 p-3 px-4 rounded-xl border border-[var(--td-component-border)] hover:bg-zinc-100 dark:hover:bg-zinc-800 transition-colors mt-2"
                    >
                      <code-icon class="opacity-80" /> {{ $t('核心依赖 (Dependencies)') }}
                    </div>
                  </template>
                  <div class="grid grid-cols-1 sm:grid-cols-2 md:grid-cols-3 gap-3 mt-3">
                    <div
                      v-for="dep in dependenciesList"
                      :key="dep.name"
                      class="flex items-center justify-between p-2.5 px-3.5 bg-zinc-50/80 dark:bg-zinc-800/50 border border-[var(--td-component-border)] rounded-lg shadow-sm transition-colors hover:bg-white dark:hover:bg-zinc-800 hover:border-[var(--color-primary)]/30"
                    >
                      <span
                        class="text-xs font-bold text-zinc-700 dark:text-zinc-300 truncate mr-3"
                        :title="dep.name"
                        >{{ dep.name }}</span
                      >
                      <span
                        class="text-[10px] font-mono font-bold px-1.5 py-0.5 rounded bg-zinc-200/50 dark:bg-zinc-700/50 text-[var(--td-text-color-secondary)] shrink-0"
                        >{{ dep.version }}</span
                      >
                    </div>
                  </div>
                </t-collapse-panel>
              </t-collapse>
            </div>
          </template>
        </div>
      </div>
    </div>
  </div>
</template>

<style scoped lang="less">
@import '@/style/scrollbar';
@reference "@/style/tailwind/index.css";

/* 首次渲染阶梯滑入动画 */
.list-item-anim {
  animation: slideUp 0.5s cubic-bezier(0.2, 0.8, 0.2, 1) backwards;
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

.custom-scrollbar {
  .scrollbar-mixin();
}

:deep(.t-timeline-item__wrapper) {
  margin-left: 0 !important;
}
:deep(.t-timeline-item__label) {
  display: none !important;
}

body .global-layout-bg.custom-theme-enabled :deep(.gold-sponsor-card),
:deep(.gold-sponsor-card),
.gold-sponsor-card {
  border-color: rgba(245, 158, 11, 0.45) !important;
  &:hover {
    border-color: rgba(245, 158, 11, 0.8) !important;
  }
}
</style>
