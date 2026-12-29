import { toDisplayString } from 'vue';
import catalogs from './catalogs';

const defaultLocale = 'zh-CN';
const names: Record<string, string> = { 'zh-CN': '简体中文', 'zh-TW': '繁體中文', 'en-US': 'English' };
const packs = new Map<string, Readonly<Record<string, string>>>([[defaultLocale, {}]]);
for (const [path, messages] of Object.entries(catalogs)) {
  const [tag] = Intl.getCanonicalLocales(path.replace(/^\.\/|\.json$/g, ''));
  if (tag !== defaultLocale) packs.set(tag, messages);
}

export const languages = Array.from(packs.keys(), value => ({
  value,
  label: names[value] ?? new Intl.DisplayNames([value], { type: 'language' }).of(value) ?? value,
}));

export function resolveLocaleTag(
  preference: string | null | undefined,
  available: readonly string[],
  fallback = defaultLocale,
): string {
  // 未设置偏好时默认保持回退语言，避免改变既有面板用户的初始界面语言。
  let tag = preference?.trim().replaceAll('_', '-').toLowerCase() ?? '';
  if (!tag) return fallback;
  // 繁体标签应先匹配繁体资源，不能按通用 zh 前缀选中简体。
  if (tag.startsWith('zh-')) {
    const exact = available.find(value => value.toLowerCase() === tag);
    if (exact) return exact;
    const tw = available.find(value => value.toLowerCase() === 'zh-tw');
    if (/^zh-(hant|tw|hk|mo)(-|$)/.test(tag) && tw) return tw;
  }
  // 与后端 MessageCatalog.SupportedLanguage 对齐：先匹配完整标签，再逐级去掉子标签回退。
  while (true) {
    const prefix = tag + '-';
    const match = available.find(value => value.toLowerCase() === tag)
      ?? available.find(value => value.toLowerCase().startsWith(prefix));
    if (match) return match;
    const split = tag.lastIndexOf('-');
    if (split < 1) return fallback;
    tag = tag.slice(0, split);
  }
}

const storageKey = 'mslx-locale';
function resolveLocale(preference: string | null) {
  return resolveLocaleTag(preference, languages.map(item => item.value), defaultLocale);
}

export const locale = resolveLocale(globalThis.localStorage?.getItem(storageKey));
export const languageHeaders = { 'Accept-Language': locale, 'X-MSLX-Language': locale };

// 重载让静态菜单和已建立的连接一起切换语言。
export function changeLocale(value: string) {
  const next = resolveLocale(value);
  if (locale === next) return;
  localStorage.setItem(storageKey, next);
  window.location.reload();
}

const messages: Readonly<Record<string, string>> = packs.get(locale) ?? {};

export function formatMessage(template: string, values?: readonly unknown[]): string {
  if (!values?.length) return template;
  return template.replace(/\{(\d+)\}/g, (placeholder, index) =>
    Number(index) < values.length ? toDisplayString(values[Number(index)]) : placeholder,
  );
}

export function t(key: string, values?: readonly unknown[]): string {
  const translation = Object.hasOwn(messages, key) ? messages[key] : undefined;
  const message = translation?.trim() ? translation : key;
  return formatMessage(message, values);
}

declare module 'vue' {
  interface ComponentCustomProperties {
    $t: typeof t;
  }
}
