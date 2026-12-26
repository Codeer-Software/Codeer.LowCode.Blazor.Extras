// AppMetadataField: アプリの説明を、ページの中から読む口 (window.appMetadata)。
//   appMetadata.guide()           → Promise<string> 最初に読む文章 (Markdown)
//   appMetadata.modules()         → Promise<object[]> モジュールの一覧
//   appMetadata.describe(module?) → Promise<object> モジュールの説明と、データの JSON の見本 (jsonTemplate)。省くと今のページのモジュール
// 画面に出ている AppMetadataField が自分を登録し、消えるときに外す。1 つも無くなったら window.appMetadata も消す (あれば使える)。
// 複数出ているとき (ヘッダーと本文など) は、最後に出たものが答える。それが消えれば、残っているものが答える

const entries = new Map();
let nextId = 1;

async function call(method, ...args) {
  const entry = [...entries.values()].pop();
  if (!entry) throw new Error('appMetadata: no AppMetadataField is on this page.');
  const [text, error] = await entry.invokeMethodAsync(method, ...args);
  if (error) throw new Error('appMetadata: ' + error);
  return text;
}

const api = {
  guide: () => call('Guide'),
  modules: async () => JSON.parse(await call('Modules')),
  describe: async (module) => JSON.parse(await call('Describe', module ?? null)),
};

export function register(dotNetRef) {
  const id = nextId++;
  entries.set(id, dotNetRef);
  window.appMetadata = api;
  return id;
}

export function unregister(id) {
  entries.delete(id);
  if (entries.size === 0) delete window.appMetadata;
}
