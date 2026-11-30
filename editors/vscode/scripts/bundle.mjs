// Bundles Fickl's output into what the extension ships: dist/extension.js (the host, CommonJS for VS Code's Node) and
// dist/webview.js with dist/webview.css (the graph view, one script for the webview's CSP). `--dev` keeps them readable.
import { build } from "esbuild";
import { copyFileSync, mkdirSync, readFileSync } from "node:fs";
import { dirname, join } from "node:path";
import { fileURLToPath } from "node:url";

const root = join(dirname(fileURLToPath(import.meta.url)), "..");
const dev = process.argv.includes("--dev");
mkdirSync(join(root, "dist"), { recursive: true });

await build({
  entryPoints: [join(root, "src/Ranvier.VSCode/fickl-out/Extension.js")],
  outfile: join(root, "dist/extension.js"),
  bundle: true,
  platform: "node",
  format: "cjs",
  target: "node20",
  external: ["vscode"],
  minify: !dev,
  sourcemap: dev ? "inline" : false,
  logLevel: "warning",
});

await build({
  entryPoints: [join(root, "src/Ranvier.VSCode.Webview/fickl-out/Main.js")],
  outfile: join(root, "dist/webview.js"),
  bundle: true,
  platform: "browser",
  format: "iife",
  target: "es2022",
  minify: !dev,
  sourcemap: dev ? "inline" : false,
  logLevel: "warning",
});

copyFileSync(join(root, "media/webview.css"), join(root, "dist/webview.css"));

// The webview's CSP allows no eval: a bundle that needs it would fail only inside VS Code
const webview = readFileSync(join(root, "dist/webview.js"), "utf8");
for (const needle of ["new Function(", "eval("]) {
  if (webview.includes(needle)) {
    console.error(`dist/webview.js uses ${needle}, which the webview's Content-Security-Policy blocks`);
    process.exit(1);
  }
}

for (const file of ["extension.js", "webview.js", "webview.css"]) {
  console.log(`dist/${file}: ${readFileSync(join(root, "dist", file)).length} bytes`);
}
