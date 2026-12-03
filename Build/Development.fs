module Build.Development

open System
open System.Diagnostics
open System.IO
open System.Text.RegularExpressions
open System.Threading
open Ranvier.Build

let project name =
    "examples/" + name + "/" + name + ".fsproj"

let watchFlags name =
    [
        "watch"
        "--non-interactive"
        "--project"
        project name
        "--no-launch-profile"
        "--no-restore"
        "--"
    ]

let configure (start: ProcessStartInfo) =
    for key, value in
        [
            "DOTNET_WATCH_RESTART_ON_RUDE_EDIT", "true"
            "DOTNET_WATCH_SUPPRESS_LAUNCH_BROWSER", "true"
            "RanvierTrace", "false"
            "NuGetAudit", "false"
            "BuildInParallel", "false"
        ] do
        start.Environment[key] <- value

let watchSmoke name label key =
    let path = Path.GetFullPath("performance/" + label + ".txt")
    let err = Path.ChangeExtension(path, "stderr.txt")
    NativeChecks.fresh path

    let start =
        ProcessStartInfo(
            "dotnet",
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        )

    for arg in
        [
            "watch"
            "--non-interactive"
            "--project"
            project name
            "run"
            "--configuration"
            "Debug"
            "--artifacts-path"
            "artifacts/" + key
            "--"
            "--verify"
        ] do
        start.ArgumentList.Add arg

    use child = new Process(StartInfo = start)
    use log = new StreamWriter(path, false)
    use errors = new StreamWriter(err, false)

    let passed =
        if name = "Showcase" then
            "showcase verification passed"
        else
            "utilities headless verification passed"

    use result = new ManualResetEventSlim(false)
    let mutable ok = false
    let mutable unsupported = false

    child.OutputDataReceived.Add(fun args ->
        if not (isNull args.Data) then
            log.WriteLine args.Data

            if args.Data.Contains(passed, StringComparison.OrdinalIgnoreCase) then
                ok <- true
                result.Set()
            elif Regex.IsMatch(args.Data, "Build FAILED|error MSB|error FS", RegexOptions.IgnoreCase) then
                result.Set())

    child.ErrorDataReceived.Add(fun args ->
        if not (isNull args.Data) then
            errors.WriteLine args.Data

            if args.Data.Contains("does not support Hot Reload", StringComparison.OrdinalIgnoreCase) then
                unsupported <- true)

    child.EnableRaisingEvents <- true
    child.Exited.Add(fun _ -> result.Set())
    child.Start() |> ignore

    try
        child.BeginOutputReadLine()
        child.BeginErrorReadLine()
        result.Wait(TimeSpan.FromSeconds 90.) |> ignore
    finally
        if not child.HasExited then
            child.Kill(true)

        child.WaitForExit()

    log.Flush()
    errors.Flush()

    if not ok || unsupported then
        failwith ("Hot reload check failed. See " + path + " and " + err)

let commands =
    command "host" {
        command "system-monitor" {
            stage "watch the interactive system monitor" {
                cmd $"dotnet watch --project examples/SystemMonitor/SystemMonitor.fsproj run"
            }
        }

        command "watch-verify" {
            stage "verify Showcase under dotnet watch" {
                env "RanvierTrace" "false"
                env "NuGetAudit" "false"
                env "BuildInParallel" "false"
                Cmd.exec "dotnet" (watchFlags "Showcase" @ [ "--verify" ])
            }
        }

        for name, key in [ "Showcase", "showcase-watch"; "Utilities", "utility-watch" ] do
            command (name.ToLowerInvariant() + "-watch-smoke") {
                stage "record the hot reload verification" {
                    let! label = Opt.string "--name" |> Opt.def (name.ToLowerInvariant() + "-watch")
                    proc { watchSmoke name label key }
                }
            }

        for name, folder in
            [
                "Showcase", "showcase-posix"
                "SystemMonitor", "system-monitor-posix"
                "Utilities", "posix-verification"
            ] do
            command (name.ToLowerInvariant() + "-posix") {
                stage ("run " + name + " in a native PTY") {
                    let artifacts = "artifacts/" + folder
                    let dll = NativeChecks.binary artifacts ("examples/" + name)

                    if name <> "Utilities" then
                        cmd
                            $"dotnet build {project name} -c Release --artifacts-path {artifacts} -p:NuGetAudit=false -p:RanvierTrace=false"

                        cmd $"dotnet {dll} --verify"

                    proc {
                        match name with
                        | "Showcase" ->
                            Probes.smoke 120 40 30 [ dll; "--smoke"; "--report=artifacts/showcase-posix-smoke.txt" ]
                        | "SystemMonitor" ->
                            Probes.smoke 120 60 20 [ dll; "--smoke" ]
                            Probes.smoke 120 60 20 [ dll; "--smoke"; "--live" ]
                        | _ -> Probes.smoke 120 40 90 [ dll; "--smoke" ]
                    }
                }
            }

        command "showcase" {
            stage "launch interactive Showcase" {
                let! noWatch = Opt.flag "--no-watch"

                proc {
                    Directory.CreateDirectory("artifacts") |> ignore
                    let report = Path.GetFullPath("artifacts/showcase-live.txt")
                    File.WriteAllText(report, "Starting showcase host..." + Environment.NewLine)

                    let run watch =
                        let start = ProcessStartInfo("dotnet", UseShellExecute = false)
                        configure start
                        start.Environment["DOTNET_CLI_TELEMETRY_OPTOUT"] <- "1"
                        start.Environment["DOTNET_NOLOGO"] <- "1"
                        start.RedirectStandardError <- watch

                        let args =
                            if watch then
                                watchFlags "Showcase"
                            else
                                [ NativeChecks.binary "" "examples/Showcase" ]

                        for arg in args @ [ "--report=" + report ] do
                            start.ArgumentList.Add arg

                        use child = Process.Start start

                        if watch then
                            File.WriteAllText("artifacts/showcase-host-errors.txt", child.StandardError.ReadToEnd())

                        child.WaitForExit()
                        child.ExitCode

                    if OperatingSystem.IsWindows() then
                        Console.Title <- "Ranvier.Terminal — Feature Showcase"

                    if noWatch || run true <> 0 then
                        if not noWatch then
                            File.AppendAllText(
                                report,
                                "Development host stopped. Starting the Release build." + Environment.NewLine
                            )

                        if run false <> 0 then
                            failwith "Showcase exited with an error."
                }
            }
        }

        command "open-showcase" {
            stage "open Showcase in a terminal window" {
                proc {
                    let shell = Path.Combine(Environment.SystemDirectory, "cmd.exe")

                    let run program args =
                        let start = ProcessStartInfo(program, UseShellExecute = true)

                        for arg in args do
                            start.ArgumentList.Add arg

                        Process.Start start

                    let launcher = Path.GetFullPath "build.cmd"

                    let launch () =
                        try
                            use terminal =
                                run
                                    "wt.exe"
                                    [
                                        "-w"
                                        "new"
                                        "--size"
                                        "140,44"
                                        "new-tab"
                                        "--title"
                                        "Ranvier Terminal Showcase"
                                        shell
                                        "/c"
                                        launcher
                                        "host"
                                        "showcase"
                                    ]

                            ()
                        with :? System.ComponentModel.Win32Exception ->
                            use console = run shell [ "/c"; launcher; "host"; "showcase" ]
                            console.WaitForExit()

                    launch ()
                }
            }
        }
    }
