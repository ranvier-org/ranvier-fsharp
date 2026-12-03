// PreviewHarness on the fake workspace.fs: the folder name, the versions of the host packages, and the files written
// under .ionide/ranvier/preview. The module is not in dist/extension.js until the host manager uses it, so the test
// bundles Fickl's output for it, with `vscode` left to the fake.
import { spawnSync } from "node:child_process";
import { createHash } from "node:crypto";
import { existsSync, mkdirSync, mkdtempSync, readFileSync, rmSync, writeFileSync } from "node:fs";
import { tmpdir } from "node:os";
import { dirname, join } from "node:path";
import { fileURLToPath } from "node:url";
import Module from "node:module";
import { build } from "esbuild";

const root = join(dirname(fileURLToPath(import.meta.url)), "..", "..");

export async function runPreviewHarnessTests({ vscode, fake, check }) {
  const scratch = mkdtempSync(join(tmpdir(), "ranvier-harness-"));
  try {
    const outfile = join(scratch, "PreviewHarness.cjs");
    await build({
      entryPoints: [join(root, "src/Ranvier.VSCode/fickl-out/PreviewHarness.js")],
      outfile, bundle: true, platform: "node", format: "cjs", target: "node20", external: ["vscode"], logLevel: "warning",
    });
    const H = Module.createRequire(import.meta.url)(outfile);
    const text = (path) => (fake.files.has(path) ? new TextDecoder().decode(fake.files.get(path)) : undefined);
    const rootUri = vscode.Uri.file("/src");
    const base = "/src/.ionide/ranvier/preview";
    const sha8 = (s) => createHash("sha256").update(s, "utf8").digest("hex").slice(0, 8);
    // A Result as Fickl compiles it: tag 0 is Ok, with its value in fields[0]
    const ok = (r) => r.tag === 0;
    const value = (r) => r.fields[0];

    const projectPath = "C:\\src\\My App é\\App.fsproj";
    const project = { path: projectPath, name: "App", targetFramework: "net10.0", ranvierView: "Ranvier.View/0.9.0", hmr: null, cssBindings: false };
    const versions = { hmr: "0.3.0", preview: "0.1.1", traced: false };

    // The folder name: the file name without its extension, then the first 8 hex of the SHA-256 of the whole path
    const name = H.folderName(projectPath);
    check(name === `App-${sha8(projectPath)}` && /^App-[0-9a-f]{8}$/.test(name), `the folder is App-<8 hex> (${name})`);
    check(H.folderName("/home/me/My.App.fsproj") === `My.App-${sha8("/home/me/My.App.fsproj")}`, "a name with dots loses only the extension");

    // The versions: the setting, then the project's own Hmr, then the table's row
    const table = { "Ranvier.View/0.9.0": { hmr: "0.3.0", preview: "0.1.1" }, "Ranvier.View/0.8.0": { hmr: "0.1.5", preview: "0.0.9" } };
    const pick = (p, setting, t = table) => H.hostVersions(p, setting, t);
    // The Preview version is pinned only beside the Hmr its row pairs it with: with another Hmr, Hmr's own dependency
    // brings the Preview it was built with (review Important 3)
    const set = pick(project, "9.9.9");
    check(ok(set) && value(set).hmr === "9.9.9" && !value(set).preview && value(set).traced === false, `the setting gives the Hmr version, and no preview version beside an Hmr that is not the row's (${value(set).preview})`);
    const setRow = pick(project, "0.3.0");
    check(ok(setRow) && value(setRow).hmr === "0.3.0" && value(setRow).preview === "0.1.1", "a setting equal to the row's Hmr keeps the row's preview");
    const bare = pick({ ...project, ranvierView: "Ranvier.View/0.7.0" }, "9.9.9");
    check(ok(bare) && value(bare).hmr === "9.9.9" && !value(bare).preview, "the setting with no row leaves the preview version out");
    const ownBare = pick({ ...project, ranvierView: "Ranvier.View/0.7.0", hmr: "Ranvier.View.WebCore.Hmr/0.3.0" }, "");
    check(ok(ownBare) && value(ownBare).hmr === "0.3.0" && !value(ownBare).preview, "the project's own Hmr with no row leaves it out too");
    const own = pick({ ...project, hmr: "Ranvier.View.WebCore.Hmr/0.2.3" }, "");
    check(ok(own) && value(own).hmr === "0.2.3" && !value(own).preview, `the project's own Hmr, not the row's, has no preview version (${value(own).preview})`);
    const ownRow = pick({ ...project, hmr: "Ranvier.View.WebCore.Hmr/0.3.0" }, "");
    check(ok(ownRow) && value(ownRow).hmr === "0.3.0" && value(ownRow).preview === "0.1.1", "the project's own Hmr equal to the row's keeps the row's preview");
    const row = pick(project, "");
    check(ok(row) && value(row).hmr === "0.3.0" && value(row).preview === "0.1.1" && value(row).note === "", "else the row of the project's Ranvier.View, with no note");
    const old = pick({ ...project, ranvierView: "Ranvier.View/0.8.0" }, "");
    check(ok(old) && value(old).hmr === "0.1.5" && value(old).preview === "0.0.9", "another row gives its own pair");
    const traced = pick({ ...project, ranvierView: "Ranvier.View.Traced/0.9.0" }, "");
    check(ok(traced) && value(traced).traced === true && value(traced).hmr === "0.3.0" && value(traced).note === "", "a traced project is flagged, and uses the row of its version");
    const none = pick({ ...project, ranvierView: "Ranvier.View/0.1.0" }, "");
    check(!ok(none) && value(none) === "the component preview needs Ranvier.View 0.9.0 or later; this project uses Ranvier.View 0.1.0", `no row, before 0.9.0, is an error that names the minimum (${value(none)})`);
    const nothing = pick({ ...project, ranvierView: null }, "");
    check(!ok(nothing), "a project without Ranvier.View is an error too");

    // The shipped table pairs Ranvier.View 0.9.0 with the fixed host
    const shipped = JSON.parse(readFileSync(join(root, "media", "preview-hosts.json"), "utf8"));
    const shippedRow = pick(project, "", shipped);
    check(ok(shippedRow) && value(shippedRow).hmr === "0.5.0" && value(shippedRow).preview === "0.2.0" && value(shippedRow).note === "", `the shipped table gives Ranvier.View 0.9.0 Hmr 0.5.0 with Preview 0.2.0 (${JSON.stringify(value(shippedRow))})`);

    // Before Ranvier.View 0.9.0 no host previews: every Hmr with a preview mode needs 0.9.0, so no setting helps, and
    // the error names that minimum instead. Past the table's rows a later Hmr may, so the setting stays the advice
    const seven = pick({ ...project, ranvierView: "Ranvier.View/0.7.0" }, "", shipped);
    check(!ok(seven) && value(seven) === "the component preview needs Ranvier.View 0.9.0 or later; this project uses Ranvier.View 0.7.0", `Ranvier.View 0.7.0 is told the minimum (${value(seven)})`);
    const tracedEight = pick({ ...project, ranvierView: "Ranvier.View.Traced/0.8.0" }, "", shipped);
    check(!ok(tracedEight) && value(tracedEight) === "the component preview needs Ranvier.View 0.9.0 or later; this project uses Ranvier.View.Traced 0.8.0", `so is a traced 0.8.0, by its own name (${value(tracedEight)})`);
    const later = pick({ ...project, ranvierView: "Ranvier.View/0.10.0" }, "", shipped);
    check(!ok(later) && value(later) === "no preview host is known for Ranvier.View/0.10.0; set ranvier.preview.hostVersion", `a Ranvier.View past the rows is pointed at the setting (${value(later)})`);

    // An Hmr older than 0.2.0, the first one with a preview mode, is refused before any file is written, by its version
    // and that minimum (review Important 2). The minimum is not the shipped table's: its row is past 0.2.0, which still
    // previews
    const before = pick({ ...project, hmr: "Ranvier.View.WebCore.Hmr/0.1.3" }, "", shipped);
    check(
      !ok(before) && value(before) === "the project references Ranvier.View.WebCore.Hmr 0.1.3, which has no preview mode; update it to 0.2.0 or later, or set ranvier.preview.hostVersion",
      `a project on Hmr 0.1.3 is told its version and the minimum (${value(before)})`
    );
    const lastOld = pick({ ...project, hmr: "Ranvier.View.WebCore.Hmr/0.1.10" }, "", shipped);
    check(
      !ok(lastOld) && value(lastOld) === "the project references Ranvier.View.WebCore.Hmr 0.1.10, which has no preview mode; update it to 0.2.0 or later, or set ranvier.preview.hostVersion",
      `so is one on 0.1.10, the last 0.1 release (${value(lastOld)})`
    );
    const tracedBefore = pick({ ...project, ranvierView: "Ranvier.View.Traced/0.9.0", hmr: "Ranvier.View.WebCore.Hmr.Traced/0.1.8" }, "", shipped);
    check(!ok(tracedBefore) && value(tracedBefore).includes("Ranvier.View.WebCore.Hmr.Traced 0.1.8, which has no preview mode; update it to 0.2.0 or later"), `and so is a traced one (${value(tracedBefore)})`);
    const released = pick({ ...project, hmr: "Ranvier.View.WebCore.Hmr/0.2.0" }, "", shipped);
    check(ok(released) && value(released).hmr === "0.2.0" && !value(released).preview && value(released).note === "", `a project on Hmr 0.2.0 is accepted, with no Preview pin (${JSON.stringify(value(released))})`);
    const tracedReleased = pick({ ...project, ranvierView: "Ranvier.View.Traced/0.9.0", hmr: "Ranvier.View.WebCore.Hmr.Traced/0.2.0" }, "", shipped);
    check(ok(tracedReleased) && value(tracedReleased).hmr === "0.2.0" && value(tracedReleased).traced === true && !value(tracedReleased).preview, `and so is a traced one (${JSON.stringify(value(tracedReleased))})`);
    const settingReleased = pick(project, "0.2.0", shipped);
    check(ok(settingReleased) && value(settingReleased).hmr === "0.2.0" && !value(settingReleased).preview, `a hostVersion of 0.2.0 is accepted, with no Preview pin (${JSON.stringify(value(settingReleased))})`);
    const overridden = pick({ ...project, hmr: "Ranvier.View.WebCore.Hmr/0.1.3" }, "0.2.0", shipped);
    check(ok(overridden) && value(overridden).hmr === "0.2.0" && !value(overridden).preview, "the setting stands in for an Hmr with no preview mode");
    const lowSetting = pick(project, "0.1.9", shipped);
    check(!ok(lowSetting) && value(lowSetting) === "ranvier.preview.hostVersion is 0.1.9, a Ranvier.View.WebCore.Hmr with no preview mode; set it to 0.2.0 or later, or clear it", `a setting with no preview mode is refused too (${value(lowSetting)})`);
    const local = pick(project, "0.2.0-local.3", shipped);
    check(ok(local) && value(local).hmr === "0.2.0-local.3" && !value(local).preview, "a prerelease of the minimum is allowed, with no preview version");

    // A Ranvier.View with no row of its own takes the nearest lower row of its major.minor, and says which (Minor 10)
    const rows = { ...table, "Ranvier.View/0.9.2": { hmr: "0.2.4", preview: "0.1.2" } };
    const between = pick({ ...project, ranvierView: "Ranvier.View/0.9.1" }, "", rows);
    check(
      ok(between) && value(between).hmr === "0.3.0" && value(between).preview === "0.1.1" && value(between).note === "no preview host is listed for Ranvier.View/0.9.1, so the one for Ranvier.View/0.9.0 is used",
      `0.9.1 takes the row of 0.9.0, and says so (${JSON.stringify(value(between))})`
    );
    const above = pick({ ...project, ranvierView: "Ranvier.View/0.9.7" }, "", rows);
    check(ok(above) && value(above).hmr === "0.2.4" && value(above).note.includes("Ranvier.View/0.9.2"), `0.9.7 takes the nearest lower row, 0.9.2 (${value(above).note})`);
    const tracedBetween = pick({ ...project, ranvierView: "Ranvier.View.Traced/0.9.1" }, "", rows);
    check(ok(tracedBetween) && value(tracedBetween).traced && value(tracedBetween).hmr === "0.3.0" && value(tracedBetween).note.includes("Ranvier.View/0.9.0"), "a traced 0.9.1 takes it too");
    const otherMinor = pick({ ...project, ranvierView: "Ranvier.View/0.10.0" }, "", rows);
    check(!ok(otherMinor) && value(otherMinor).startsWith("no preview host is known for Ranvier.View/0.10.0"), "another minor takes no row");
    const onlyHigher = pick({ ...project, ranvierView: "Ranvier.View/0.9.1" }, "", { "Ranvier.View/0.9.2": rows["Ranvier.View/0.9.2"] });
    check(!ok(onlyHigher), "nor does a higher row of the same minor");

    // The target framework: .NET 10 or later, which the host packages target (Minor 8)
    const framework = (tfm) => H.frameworkProblem({ ...project, targetFramework: tfm });
    check(framework("net10.0") == null && framework("net11.0") == null && framework("net10.0-windows") == null, "net10.0 and later are previewable");
    check(framework("") === "the preview needs a project that targets .NET 10 or later, and App targets no .NET the F# language server knows (a netstandard or .NET Framework project cannot be previewed)", `an empty framework is told (${framework("")})`);
    check(framework(null)?.startsWith("the preview needs a project that targets .NET 10 or later"), "and so is none");
    check(framework("net8.0") === "the preview needs a project that targets .NET 10 or later; App targets net8.0", `an older .NET is told (${framework("net8.0")})`);
    check(!!framework("netstandard2.0") && !!framework("net48"), "and so are netstandard and .NET Framework");

    // write: the folder and its files
    const folder = await H.write(rootUri, project, versions);
    const dir = `${base}/${name}`;
    check(folder.fsPath === dir, `write returns the folder (${folder.fsPath})`);
    check(text(`${base}/.gitignore`) === "*\n", "the root holds a .gitignore of *");
    check(text(`${dir}/Directory.Build.props`) === "<Project />\n" && text(`${dir}/Directory.Build.targets`) === "<Project />\n", "empty Directory.Build props and targets");
    const packages = text(`${dir}/Directory.Packages.props`) ?? "";
    check(/<ManagePackageVersionsCentrally>false<\/ManagePackageVersionsCentrally>/.test(packages), "central package management is off");
    const proj = text(`${dir}/Preview.Host.fsproj`) ?? "";
    check(proj.includes("<OutputType>Exe</OutputType>") && proj.includes("<TargetFramework>net10.0</TargetFramework>"), "an exe for the project's framework");
    check(proj.includes(`<ProjectReference Include="${projectPath}" RanvierPreview="true" />`), "the ProjectReference holds the path unchanged, marked as the previewed project");
    check(proj.includes('<PackageReference Include="Ranvier.View.WebCore.Hmr" Version="0.3.0" />') && proj.includes('<PackageReference Include="Ranvier.View.Preview" Version="0.1.1" />'), "the host packages at the chosen versions");
    check(!proj.includes(".Traced"), "an untraced project uses the untraced packages");
    check(/<Target Name="CopyProjectOutput" AfterTargets="Build"/.test(proj), "CopyProjectOutput runs after Build");
    check(/<Compile Include="Program.fs" \/>/.test(proj), "Program.fs is the one compiled file");
    check(/\r/.test(proj) === false, "LF line endings");
    const program = text(`${dir}/Program.fs`) ?? "";
    check(program.includes("[<EntryPoint>]") && program.includes("Ranvier.View.WebCore.Hmr.Dev.Preview argv"), "Program.fs is the entry point calling Dev.Preview");

    // A path that XML must escape, and the traced packages
    const odd = { ...project, path: "C:\\src\\R&D <x>\\\"Lib\".fsproj", name: "Lib", ranvierView: "Ranvier.View.Traced/0.9.0" };
    const oddFolder = await H.write(rootUri, odd, { ...versions, traced: true });
    const oddProj = text(`${oddFolder.fsPath}/Preview.Host.fsproj`) ?? "";
    check(oddProj.includes('Include="C:\\src\\R&amp;D &lt;x&gt;\\&quot;Lib&quot;.fsproj"'), "the path is XML-escaped");
    check(oddProj.includes('"Ranvier.View.WebCore.Hmr.Traced"') && oddProj.includes('"Ranvier.View.Preview.Traced"'), "a traced project uses the traced packages");

    // MSBuild's own syntax in a path: ; and % are escaped before the XML is
    const semi = await H.write(rootUri, { ...project, path: String.raw`C:\src\A;B%20C\App.fsproj` }, versions);
    const semiProj = text(`${semi.fsPath}/Preview.Host.fsproj`) ?? "";
    check(semiProj.includes(String.raw`<ProjectReference Include="C:\src\A%3BB%2520C\App.fsproj" RanvierPreview="true" />`), "MSBuild-special characters in the path are escaped");
    check(
      /%\(_ResolvedProjectReferencePaths\.RanvierPreview\)/.test(proj) && /carries the previewed project/.test(proj) && /preview-copied\.txt/.test(proj),
      "the copy target takes the previewed project's output alone, guards its input and keeps a list of what it copied"
    );

    // With no preview version the project has no explicit Preview reference: Hmr's dependency brings it. A project on
    // Hmr 0.2.0 gets that Hmr alone, and 0.2.0's dependency brings Preview 0.1.0
    const leanProject = { ...project, path: String.raw`C:\src\Lean\Lean.fsproj`, hmr: "Ranvier.View.WebCore.Hmr/0.2.0" };
    const leanVersions = pick(leanProject, "", shipped);
    const lean = await H.write(rootUri, leanProject, ok(leanVersions) ? value(leanVersions) : { hmr: "", preview: "", traced: false });
    const leanProj = text(`${lean.fsPath}/Preview.Host.fsproj`) ?? "";
    check(leanProj.includes('<PackageReference Include="Ranvier.View.WebCore.Hmr" Version="0.2.0" />') && !leanProj.includes("Ranvier.View.Preview"), "a project on Hmr 0.2.0 gets that Hmr, and no Preview reference");

    // A second write changes nothing
    const writes = [];
    const writeFile = vscode.workspace.fs.writeFile;
    vscode.workspace.fs.writeFile = async (uri, content) => { writes.push(uri.fsPath); return writeFile(uri, content); };
    await H.write(rootUri, project, versions);
    check(writes.length === 0, `a second write writes nothing (${writes.join(", ")})`);
    // and a changed version rewrites the project file alone
    await H.write(rootUri, project, { ...versions, preview: "0.1.0" });
    check(writes.length === 1 && writes[0] === `${dir}/Preview.Host.fsproj`, `a new version rewrites the project file alone (${writes.join(", ")})`);
    vscode.workspace.fs.writeFile = writeFile;

    // writeProps: true when it wrote
    const first = await H.writeProps(folder, "Ns_counter", "module A\n");
    const again = await H.writeProps(folder, "Ns_counter", "module A\n");
    const changed = await H.writeProps(folder, "Ns_counter", "module B\n");
    check(first === true && again === false && changed === true, `writeProps is true, false, then true (${first}, ${again}, ${changed})`);
    check(text(`${dir}/props/Ns_counter.fs`) === "module B\n", "into props/<key>.fs");

    await runHarnessBuild({ H, vscode, check, text, versions, scratch });
  } finally {
    rmSync(scratch, { recursive: true, force: true });
  }
}

/// A real `dotnet build` of the harness's CopyProjectOutput target over a project with a ProjectReference of its own:
/// App references Lib and writes late.css into its output after its build, as a CSS extraction would. The harness is
/// the one `write` gives, without the host packages and with a Program.fs that calls nothing, so the build needs no
/// package beyond the SDK's. MSBuild adds Lib to the harness's resolved references too (a transitive reference).
async function runHarnessBuild({ H, vscode, check, text, versions, scratch }) {
  const real = join(scratch, "build");
  const put = (path, content) => {
    mkdirSync(dirname(join(real, path)), { recursive: true });
    writeFileSync(join(real, path), content);
  };
  // Isolated from any props above the temp folder, on the SDK the extension builds with
  put("Directory.Build.props", "<Project />\n");
  put("Directory.Build.targets", "<Project />\n");
  put("Directory.Packages.props", "<Project>\n  <PropertyGroup>\n    <ManagePackageVersionsCentrally>false</ManagePackageVersionsCentrally>\n  </PropertyGroup>\n</Project>\n");
  put("global.json", JSON.stringify({ sdk: JSON.parse(readFileSync(join(root, "global.json"), "utf8")).sdk }));
  const csproj = (more) => `<Project Sdk="Microsoft.NET.Sdk">\n  <PropertyGroup>\n    <TargetFramework>net10.0</TargetFramework>\n  </PropertyGroup>\n${more}</Project>\n`;
  put("Lib/Lib.csproj", csproj(""));
  put("Lib/Lib.cs", "namespace Lib { public static class Core { public static int Answer => 42; } }\n");
  put(
    "App/App.csproj",
    csproj(
      '  <ItemGroup>\n    <ProjectReference Include="../Lib/Lib.csproj" />\n  </ItemGroup>\n' +
        '  <Target Name="WriteLate" AfterTargets="Build">\n    <WriteLinesToFile File="$(OutDir)late.css" Lines="body { margin: 0 }" Overwrite="true" />\n  </Target>\n'
    )
  );
  put("App/App.cs", "namespace App { public static class Page { public static int Answer => Lib.Core.Answer; } }\n");

  const appPath = join(real, "App", "App.csproj");
  const project = { path: appPath, name: "App", targetFramework: "net10.0", ranvierView: "Ranvier.View/0.9.0", hmr: null, cssBindings: false };
  const folder = await H.write(vscode.Uri.file("/src"), project, versions);
  const generated = text(`${folder.fsPath}/Preview.Host.fsproj`) ?? "";
  const hostLines = generated.split("\n").filter((l) => /PackageReference Include="Ranvier\.View\./.test(l));
  check(hostLines.length === 2, `the harness references the two host packages (${hostLines.length})`);
  const harness = join(real, "harness");
  put("harness/Preview.Host.fsproj", generated.split("\n").filter((l) => !hostLines.includes(l)).join("\n"));
  put("harness/Program.fs", "module Preview.Host.Program\n\n[<EntryPoint>]\nlet main _ = 0\n");
  for (const name of ["Directory.Build.props", "Directory.Build.targets", "Directory.Packages.props"]) put(`harness/${name}`, text(`${folder.fsPath}/${name}`) ?? "");

  // No build node, MSBuild server or compiler server outlives the build
  const env = { ...process.env, MSBUILDDISABLENODEREUSE: "1", DOTNET_CLI_USE_MSBUILD_SERVER: "0", DOTNET_CLI_TELEMETRY_OPTOUT: "1", DOTNET_NOLOGO: "1" };
  const args = ["build", join(harness, "Preview.Host.fsproj"), "-c", "Debug", "-nologo", "-nodeReuse:false", "-v:q", "-p:UseSharedCompilation=false"];
  const build = () => {
    const started = Date.now();
    const r = spawnSync("dotnet", args, { cwd: harness, env, encoding: "utf8", timeout: 300000, windowsHide: true });
    const errors = `${r.stdout ?? ""}${r.stderr ?? ""}`.split("\n").filter((l) => /error/i.test(l)).slice(0, 3).join(" | ");
    return { code: r.status, errors, seconds: Math.round((Date.now() - started) / 1000) };
  };
  const out = join(harness, "bin", "Debug", "net10.0");
  const firstBuild = build();
  check(firstBuild.code === 0, `the harness over a project with a reference of its own builds (exit ${firstBuild.code}, ${firstBuild.seconds} s: ${firstBuild.errors})`);
  check(existsSync(join(out, "late.css")) && existsSync(join(out, "App.dll")) && existsSync(join(out, "Lib.dll")), "and holds the project's output, the file written after its build included");
  const copied = existsSync(join(harness, "obj", "preview-copied.txt")) ? readFileSync(join(harness, "obj", "preview-copied.txt"), "utf8") : "";
  check(/^late\.css\r?$/m.test(copied), `the copied-files list names late.css (${JSON.stringify(copied.slice(0, 80))})`);
  const secondBuild = build();
  check(secondBuild.code === 0, `and builds again (exit ${secondBuild.code}, ${secondBuild.seconds} s: ${secondBuild.errors})`);
}
