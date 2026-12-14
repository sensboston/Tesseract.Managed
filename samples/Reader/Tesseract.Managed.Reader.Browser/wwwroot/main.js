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

// A phone may take the graphics (WebGL) away from a page in the background, and the views cannot draw again without them.
// The page then starts again (when it is shown), and the book that was open comes back from the server (Program.cs).
let graphicsLost = false;
function restart() {
  sessionStorage.setItem('reader-resume', '1');
  location.reload();
}
document.addEventListener('webglcontextlost', () => {
  graphicsLost = true;
  if (document.visibilityState === 'visible') {
    restart();
  }
}, true);
document.addEventListener('visibilitychange', () => {
  if (graphicsLost && document.visibilityState === 'visible') {
    restart();
  }
});
// Swipes are seen here, in the touch events of the browser, and given to the app: Chrome on Android cuts the pointer events
// of a horizontal swipe short (they did not reach the app), while its touch events come whole.
let swipeHandler = null;
let swipeStart = null;
globalThis.readerOnSwipe = (handler) => { swipeHandler = handler; };
// On the way down (capture), before the app sees the touch and may stop it.
window.addEventListener('touchstart', (e) => {
  swipeStart = e.touches.length === 1 ? { x: e.touches[0].clientX, y: e.touches[0].clientY, t: Date.now() } : null;
}, { passive: true, capture: true });
window.addEventListener('touchend', (e) => {
  const start = swipeStart;
  swipeStart = null;
  if (!start || !swipeHandler || e.changedTouches.length !== 1) {
    return;
  }
  const dx = e.changedTouches[0].clientX - start.x;
  const dy = e.changedTouches[0].clientY - start.y;
  if (Math.abs(dx) > 50 && Math.abs(dx) > 2 * Math.abs(dy) && Date.now() - start.t < 1000) {
    swipeHandler(dx < 0 ? -1 : 1);
  }
}, { passive: true, capture: true });
globalThis.readerTakeResume = () => {
  const resume = sessionStorage.getItem('reader-resume') === '1';
  sessionStorage.removeItem('reader-resume');
  return resume;
};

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
// The SHA-256 of a file of a book (its id on the server of the site), by the crypto of the browser.
globalThis.readerSha256 = async (view) => {
  const bytes = view.slice();
  const digest = new Uint8Array(await crypto.subtle.digest('SHA-256', bytes));
  return Array.from(digest, b => b.toString(16).padStart(2, '0')).join('');
};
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
