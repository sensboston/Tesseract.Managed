// Starts the .NET runtime of the Reader. The two functions below are called from Program.cs (JSImport).
import { dotnet } from './_framework/dotnet.js';

globalThis.readerPageUrl = () => globalThis.location.href;
globalThis.readerLoadingText = (text) => {
  const element = document.getElementById('loading-text');
  if (element && text) {
    element.textContent = text;
  }
};

globalThis.readerRemoveLoading = () => document.getElementById('loading')?.remove();

// The screen stays on while the book is recognized: .NET here has one thread, and when the screen goes dark the browser
// hides the page and runs its timers once a minute, which nearly stops the recognition. The browser lets the lock go when
// the page is hidden, so it is asked for again when the page is back.
let keepAwake = false;
let wakeLock = null;
async function requestWakeLock() {
  try {
    wakeLock = keepAwake && document.visibilityState === 'visible' ? await navigator.wakeLock?.request('screen') : null;
  } catch {
    wakeLock = null;
  }
}
globalThis.readerKeepAwake = (on) => {
  keepAwake = on;
  if (on) {
    requestWakeLock();
  } else {
    wakeLock?.release().catch(() => {});
    wakeLock = null;
  }
};
document.addEventListener('visibilitychange', () => {
  if (keepAwake && document.visibilityState === 'visible') {
    requestWakeLock();
  }
});

const runtime = await dotnet.withApplicationArgumentsFromQuery().create();
const config = runtime.getConfig();
await runtime.runMain(config.mainAssemblyName, [globalThis.location.href]);
