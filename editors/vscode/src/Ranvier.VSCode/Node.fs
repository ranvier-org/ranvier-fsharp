/// The Node APIs the preview host manager uses, over `require("child_process")` and `require("net")`: a child process,
/// its output, its exit and the kill of its tree, and a connection to a named pipe. The generated bindings cover VS Code
/// alone.
module Ranvier.VSCode.Node

open Fable.Core
open Fable.Core.JsInterop

/// A child's stdout or stderr
type Readable =
    /// Delivers the bytes as UTF-8 text, a character split between two chunks kept whole
    [<Emit("$0.setEncoding('utf8')")>]
    abstract utf8: unit -> unit

    [<Emit("$0.on('data', $1)")>]
    abstract onText: (string -> unit) -> unit

type ChildProcess =
    /// Undefined when the process did not start
    abstract pid: int
    abstract stdout: Readable
    abstract stderr: Readable

    /// The exit code, or null for a process a signal ended. stdout and stderr can still hold output.
    [<Emit("$0.on('exit', $1)")>]
    abstract onExit: (obj -> unit) -> unit

    /// After the exit, once stdout and stderr are closed: the exit code, or null
    [<Emit("$0.on('close', $1)")>]
    abstract onClose: (obj -> unit) -> unit

    /// The process could not start, or a kill failed
    [<Emit("$0.on('error', $1)")>]
    abstract onError: (obj -> unit) -> unit

type Socket =
    [<Emit("$0.write($1)")>]
    abstract write: byte[] -> unit

    [<Emit("$0.on('connect', $1)")>]
    abstract onConnect: (unit -> unit) -> unit

    [<Emit("$0.on('data', $1)")>]
    abstract onData: (byte[] -> unit) -> unit

    /// After an error too
    [<Emit("$0.on('close', $1)")>]
    abstract onClose: (unit -> unit) -> unit

    /// A connection refused or broken: `close` follows. Without a listener, Node throws it.
    [<Emit("$0.on('error', $1)")>]
    abstract onError: (obj -> unit) -> unit

    abstract destroy: unit -> unit

let isWindows: bool = emitJsExpr () "process.platform === 'win32'"

/// Starts `command` without a shell, its stdout and stderr piped and no window. Outside Windows it leads a process group
/// of its own, so `killTree` reaches what it starts.
let spawn (command: string) (args: string[]) : ChildProcess =
    emitJsExpr
        (command, args, isWindows)
        "require('child_process').spawn($0, $1, { stdio: ['ignore', 'pipe', 'pipe'], windowsHide: true, detached: !$2 })"

/// Kills the process and every process it started: `taskkill /T /F` on Windows, SIGKILL to its process group elsewhere
let killTree (child: ChildProcess) : unit =
    if not (isNull (box child.pid)) then
        if isWindows then
            emitJsStatement
                child.pid
                "require('child_process').spawn('taskkill', ['/T', '/F', '/PID', String($0)], { stdio: 'ignore', windowsHide: true }).on('error', () => {})"
        else
            emitJsStatement child.pid "try { process.kill(-$0, 'SIGKILL'); } catch (e) { }"

/// The message of an error event
let errorText (error: obj) : string =
    emitJsExpr error "String(($0 && $0.message) || $0)"

/// Connects to the named pipe at `path`
let connect (path: string) : Socket =
    emitJsExpr path "require('net').connect($0)"

/// Where a .NET NamedPipeServerStream of this name listens: \\.\pipe\<name> on Windows, else the Unix socket
/// <Path.GetTempPath()>CoreFxPipe_<name>. On Unix, Path.GetTempPath() is TMPDIR with a trailing slash, or /tmp/ without
/// it; Node's os.tmpdir() reads TMP and TEMP too, so it can name another folder.
let pipePath (name: string) : string =
    if isWindows then
        "\\\\.\\pipe\\" + name
    else
        let temp: string = emitJsExpr () "process.env.TMPDIR"

        let folder =
            if System.String.IsNullOrEmpty temp then "/tmp/"
            elif temp.EndsWith "/" then temp
            else temp + "/"

        folder + "CoreFxPipe_" + name

/// The full path of `path`, against the working folder when it is relative
let fullPath (path: string) : string =
    emitJsExpr path "require('path').resolve($0)"

/// The full path of `path`, against the folder `from` when it is relative
let resolveFrom (from: string) (path: string) : string =
    emitJsExpr (from, path) "require('path').resolve($0, $1)"

/// The parts joined with the platform's separator
let join (parts: string[]) : string =
    emitJsExpr parts "require('path').join(...$0)"

/// `count` random bytes as lowercase hex
let randomHex (count: int) : string =
    emitJsExpr count "require('crypto').randomBytes($0).toString('hex')"

let now () : float = emitJsExpr () "Date.now()"
