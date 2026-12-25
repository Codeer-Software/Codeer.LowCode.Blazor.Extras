// JsonTransferField: ページの中から画面のデータを JSON で出し入れする口 (window.jsonTransfer)。
// 画面に出ている JsonTransferField が自分を登録し、消えるときに外す。
//   jsonTransfer.list()             → [{ module, field }] 今の画面で使えるもの
//   jsonTransfer.get(target?)       → Promise<string> 画面のデータの JSON
//   jsonTransfer.set(json, target?) → Promise<{ ok, message }> JSON を画面に入れる (保存はしない)。json は文字でもオブジェクトでもよい
// target は "モジュール名.フィールド名" かモジュール名。画面に 1 つしか無ければ省ける。
// 同じ画面 (モジュール) に名前の違うフィールドを複数置いてあるとき (コピーだけ・貼り付けだけのボタンなど) は、どれを使っても同じなので最初のものを使う

const entries = new Map();
let nextId = 1;

function find(target) {
  const all = [...entries.values()];
  const found = target ? all.filter(e => e.module + '.' + e.field === target || e.module === target) : all;
  if (found.length === 1) return found[0];
  if (found.length > 1 && found.every(e => e.module === found[0].module) && new Set(found.map(e => e.field)).size === found.length) return found[0];
  const names = all.map(e => e.module + '.' + e.field).join(', ');
  if (found.length === 0) throw new Error(target ? `jsonTransfer: '${target}' is not on this page. Available: ${names}` : 'jsonTransfer: no JsonTransferField is on this page.');
  throw new Error(`jsonTransfer: specify the target. Available: ${names}`);
}

if (!window.jsonTransfer) {
  window.jsonTransfer = {
    list: () => [...entries.values()].map(e => ({ module: e.module, field: e.field })),
    get: async (target) => await find(target).dotNetRef.invokeMethodAsync('GetJson'),
    set: async (json, target) => await find(target).dotNetRef.invokeMethodAsync('SetJson', typeof json === 'string' ? json : JSON.stringify(json)),
  };
}

export function register(module, field, dotNetRef) {
  const id = nextId++;
  entries.set(id, { module, field, dotNetRef });
  return id;
}

export function unregister(id) {
  entries.delete(id);
}

// ダイアログの入力欄にフォーカスを入れる。開いた直後にダイアログの側がフォーカスを外すことがあるので、
// しばらくの間は、どこにも移らずに外されたら入れ直す
export function focusText(element) {
  if (!element) return;
  element.focus();
  const onBlur = e => {
    if (e.relatedTarget) return;
    setTimeout(() => {
      if (element.isConnected && (!document.activeElement || document.activeElement === document.body)) element.focus();
    }, 0);
  };
  element.addEventListener('blur', onBlur);
  setTimeout(() => element.removeEventListener('blur', onBlur), 1000);
}
