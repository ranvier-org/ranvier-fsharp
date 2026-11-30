// Regenerates bindings/*.fs from the @types packages package.json pins, with Xantham (the local tool in
// dotnet-tools.json). Run `dotnet tool restore` and `dotnet xantham tsc init` once first. The bindings are checked in,
// so a build never needs Xantham or TypeScript.
import { execFileSync } from "node:child_process";
import { copyFileSync, mkdtempSync, rmSync } from "node:fs";
import { tmpdir } from "node:os";
import { dirname, join } from "node:path";
import { fileURLToPath } from "node:url";

const root = join(dirname(fileURLToPath(import.meta.url)), "..");
const packages = [
  ["@types/vscode", "Vscode.fs"],
  ["@types/vscode-webview", "VscodeWebview.fs"],
];

for (const [pkg, file] of packages) {
  const out = mkdtempSync(join(tmpdir(), "ranvier-bindings-"));
  try {
    execFileSync("dotnet", ["tool", "run", "xantham", "generate", join("node_modules", pkg), "-o", out, "--banner", "never", "--quiet"], {
      cwd: root,
      stdio: "inherit",
    });
    copyFileSync(join(out, file), join(root, "bindings", file));
    console.log(`bindings/${file} <- ${pkg}`);
  } finally {
    rmSync(out, { recursive: true, force: true });
  }
}
