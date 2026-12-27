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

const storageKey = 'mslx-locale';
function resolveLocale(preference: string | null) {
  const tag = preference?.trim().replaceAll('_', '-').toLowerCase() ?? '';
  const exact = languages.find(({ value }) => value.toLowerCase() === tag);
  if (exact) return exact.value;
  if (/^zh-(hant|tw|hk|mo)(-|$)/.test(tag) && packs.has('zh-TW')) return 'zh-TW';
  return defaultLocale;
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

export function t(key: string, values?: readonly unknown[]): string {
  const translation = Object.hasOwn(messages, key) ? messages[key] : undefined;
  const message = translation?.trim() ? translation : key;
  if (!values?.length) return message;
  return message.replace(/\{(\d+)\}/g, (placeholder, index) =>
    Number(index) < values.length ? toDisplayString(values[Number(index)]) : placeholder,
  );
}

declare module 'vue' {
  interface ComponentCustomProperties {
    $t: typeof t;
  }
}
