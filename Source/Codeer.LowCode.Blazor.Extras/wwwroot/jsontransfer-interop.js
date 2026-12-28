// JsonTransferField のダイアログ

// ダイアログの入力欄にフォーカスを入れて、全部選ぶ。開いた直後にダイアログの側がフォーカスを外すことがあるので、
// しばらくの間は、どこにも移らずに外されたら入れ直す
export function focusText(element) {
  if (!element) return;
  element.focus();
  element.select();
  const onBlur = e => {
    if (e.relatedTarget) return;
    setTimeout(() => {
      if (element.isConnected && (!document.activeElement || document.activeElement === document.body)) element.focus();
    }, 0);
  };
  element.addEventListener('blur', onBlur);
  setTimeout(() => element.removeEventListener('blur', onBlur), 1000);
}
