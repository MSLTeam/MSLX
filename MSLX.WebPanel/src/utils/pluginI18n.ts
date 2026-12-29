import { inject, provide } from 'vue';
import { formatMessage, languageHeaders, languages, locale, resolveLocaleTag, t as hostTranslate } from '@/i18n';

export type PluginI18nDictionary = Readonly<Record<string, string>>;
export type PluginI18nMessages = Readonly<Record<string, PluginI18nDictionary>>;

export interface PluginI18nOptions {
  defaultLocale?: string;
}

export interface PluginI18nInstance {
  readonly locale: string;
  readonly defaultLocale: string;
  readonly languages: readonly string[];
  readonly t: (key: string, values?: readonly unknown[]) => string;
}

export type PluginI18nSpec =
  | PluginI18nInstance
  | {
      defaultLocale?: string;
      messages?: PluginI18nMessages;
    };

const pluginI18nKey = Symbol.for('MSLX.PluginI18n');

function canonicalizeTag(tag: string | undefined, fallback = 'zh-CN'): string {
  if (!tag?.trim()) return fallback;
  try {
    return Intl.getCanonicalLocales(tag.trim().replaceAll('_', '-'))[0] ?? fallback;
  } catch {
    return fallback;
  }
}

export function createPluginI18n(
  messages: PluginI18nMessages = {},
  options: PluginI18nOptions = {},
): PluginI18nInstance {
  const defaultLocale = canonicalizeTag(options.defaultLocale, 'zh-CN');
  const packs = new Map<string, PluginI18nDictionary>([[defaultLocale, {}]]);

  for (const [rawTag, dict] of Object.entries(messages)) {
    if (!dict || typeof dict !== 'object') continue;
    let tag: string;
    try {
      [tag] = Intl.getCanonicalLocales(rawTag.trim().replaceAll('_', '-'));
    } catch {
      continue;
    }
    if (tag && tag !== defaultLocale) packs.set(tag, dict);
  }

  const available = Array.from(packs.keys());
  const activeLocale = resolveLocaleTag(locale, available, defaultLocale);
  const activePack = packs.get(activeLocale) ?? {};

  const translate = (key: string, values?: readonly unknown[]): string => {
    const raw = activeLocale !== defaultLocale && Object.hasOwn(activePack, key) ? activePack[key] : undefined;
    const template = typeof raw === 'string' && raw.trim() ? raw : key;
    return formatMessage(template, values);
  };

  return Object.freeze({
    locale: activeLocale,
    defaultLocale,
    languages: Object.freeze(available),
    t: translate,
  });
}

export function normalizePluginI18n(spec?: PluginI18nSpec): PluginI18nInstance {
  if (!spec || typeof spec !== 'object') return createPluginI18n();
  if ('t' in spec && typeof spec.t === 'function') return spec;
  const config = spec as { defaultLocale?: string; messages?: PluginI18nMessages };
  return createPluginI18n(config.messages, { defaultLocale: config.defaultLocale });
}

export function providePluginI18n(instance: PluginI18nInstance) {
  provide(pluginI18nKey, instance);
}

export function usePluginI18n(): PluginI18nInstance {
  return inject<PluginI18nInstance | null>(pluginI18nKey, null) ?? createPluginI18n();
}

export const hostPluginI18n = Object.freeze({
  locale,
  languages,
  languageHeaders,
  resolveLocale: (preference?: string | null) =>
    resolveLocaleTag(preference, languages.map(item => item.value)),
  create: createPluginI18n,
  use: usePluginI18n,
  t: hostTranslate,
});
