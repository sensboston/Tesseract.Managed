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

if (!globalThis.crossOriginIsolated) {
  document.getElementById('loading-text').textContent =
    'This page needs a browser with SharedArrayBuffer (a current Chrome, Edge, Firefox or Safari).';
} else {
  const runtime = await dotnet.withApplicationArgumentsFromQuery().create();
  const config = runtime.getConfig();
  await runtime.runMain(config.mainAssemblyName, [globalThis.location.href]);
}
