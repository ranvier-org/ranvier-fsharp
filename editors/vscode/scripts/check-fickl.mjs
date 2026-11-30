// The extension builds with the latest Fickl: this compares global.json's Fickl.Sdk with nuget.org's newest stable
// version. A newer one fails, or, with --warn, prints a GitHub Actions warning and passes.
import { readFileSync } from "node:fs";
import { dirname, join } from "node:path";
import { fileURLToPath } from "node:url";

const root = join(dirname(fileURLToPath(import.meta.url)), "..");
const pinned = JSON.parse(readFileSync(join(root, "global.json"), "utf8"))["msbuild-sdks"]["Fickl.Sdk"];
const warnOnly = process.argv.includes("--warn");

const index = await fetch("https://api.nuget.org/v3-flatcontainer/fickl.sdk/index.json").then((r) => {
  if (!r.ok) throw new Error(`nuget.org answered ${r.status}`);
  return r.json();
});

const parse = (v) => v.split(".").map((n) => parseInt(n, 10));
const newer = (a, b) => {
  const [x, y] = [parse(a), parse(b)];
  for (let i = 0; i < Math.max(x.length, y.length); i++) if ((x[i] ?? 0) !== (y[i] ?? 0)) return (x[i] ?? 0) > (y[i] ?? 0);
  return false;
};
const stable = index.versions.filter((v) => !v.includes("-"));
const latest = stable.reduce((best, v) => (newer(v, best) ? v : best), stable[0]);

if (newer(latest, pinned)) {
  const message = `Fickl.Sdk ${latest} is out; editors/vscode/global.json pins ${pinned}. Raise it (and check the build) to stay on the latest Fickl.`;
  if (warnOnly) {
    console.log(`::warning file=editors/vscode/global.json::${message}`);
  } else {
    console.error(message);
    process.exit(1);
  }
} else {
  console.log(`Fickl.Sdk ${pinned} is the latest.`);
}
