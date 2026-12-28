// 路由在应用挂载前就会取词，按语言标签命名的 JSON 需在此时可用。
export default import.meta.glob<Record<string, string>>('./*.json', { eager: true, import: 'default' });
