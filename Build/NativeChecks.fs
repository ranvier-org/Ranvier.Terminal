module Build.NativeChecks

open System
open System.Diagnostics
open System.Globalization
open System.IO
open Ranvier.Build

let binary artifacts (folder: string) =
    let name = Path.GetFileName(folder)

    if String.IsNullOrEmpty artifacts then
        Path.Combine(folder, "bin/Release/net10.0", name + ".dll")
    else
        Path.Combine(artifacts, "bin", name, "release", name + ".dll")

let loggedChild (log: string) (args: string array) =
    // ShellExecute gives this process its own console. Preserve its input and output when
    // capturing the test process's stderr from a non-interactive outer caller.
    let start =
        ProcessStartInfo("dotnet", UseShellExecute = false, RedirectStandardError = true)

    for arg in args do
        start.ArgumentList.Add arg

    use child = Process.Start start
    use file = File.Create log
    child.StandardError.BaseStream.CopyTo file
    child.WaitForExit()
    child.ExitCode

let hidden (args: string list) (timeout: int) (errors: string option) =
    let captureInConsole = OperatingSystem.IsWindows() && errors.IsSome

    let start =
        ProcessStartInfo(
            (if captureInConsole then
                 Environment.ProcessPath
             else
                 "dotnet"),
            WindowStyle = ProcessWindowStyle.Hidden,
            UseShellExecute = (captureInConsole || errors.IsNone)
        )

    if captureInConsole then
        start.ArgumentList.Add "--hidden-dotnet"
        start.ArgumentList.Add errors.Value

    for arg in args do
        start.ArgumentList.Add arg

    start.RedirectStandardError <- errors.IsSome && not captureInConsole
    use child = Process.Start start

    let stderr =
        if start.RedirectStandardError then
            Some(child.StandardError.ReadToEndAsync())
        else
            None

    try
        if not (child.WaitForExit(timeout * 1000)) then
            child.Kill(true)
            child.WaitForExit()
            failwith ("Timed out running dotnet " + String.concat " " args)
    finally
        match errors, stderr with
        | Some path, Some output -> File.WriteAllText(path, output.GetAwaiter().GetResult())
        | _ -> ()

    if child.ExitCode <> 0 then
        errors |> Option.iter (fun file -> Console.Error.Write(File.ReadAllText file))
        failwith ("dotnet exited with " + string child.ExitCode)

let artifactsOption = Opt.string "--artifacts-path" |> Opt.def ""
let evidence name = Path.Combine("performance", name)

let fresh path =
    if File.Exists path then
        failwith ("Evidence already exists: " + path)

let smoke =
    command "smoke" {
        for name in [ "native"; "showcase"; "utilities"; "system-monitor" ] do
            command name {
                stage ("verify " + name + " in a hidden host") {
                    let! artifacts = artifactsOption
                    and! interval = Opt.int "--interval-ms" |> Opt.def 500

                    proc {
                        Directory.CreateDirectory "artifacts" |> ignore

                        let run folder flags seconds errors =
                            hidden (binary artifacts folder :: flags) seconds errors

                        match name with
                        | "native" ->
                            let report = "artifacts/native-verification.txt"
                            run "tests/Ranvier.Terminal.Tests" [ "--native"; report ] 15 None
                            Console.Write(File.ReadAllText report)
                            run "examples/Dashboard" [ "--smoke"; "--sync" ] 15 None
                        | "showcase" ->
                            run "examples/Showcase" [ "--smoke"; "--report=artifacts/showcase-smoke.txt" ] 15 None
                        | "utilities" ->
                            run "examples/Utilities" [ "--verify"; "--pty" ] 30 None
                            run "examples/Utilities" [ "--smoke" ] 30 (Some "artifacts/utilities-smoke-errors.txt")
                        | _ ->
                            for mode in [ "demo"; "live" ] do
                                let flags = if mode = "live" then [ "--live" ] else []

                                run
                                    "examples/SystemMonitor"
                                    ([ "--smoke"; "--interval-ms=" + string interval ] @ flags)
                                    20
                                    (Some("artifacts/system-monitor-" + mode + ".stderr.txt"))
                    }
                }
            }
    }

let measurements =
    command "probe" {
        for name, folder, filename, timeout, protect in
            [
                "host", "HostProbe", "host-native.txt", 60, true
                "monitor", "MonitorProbe", "monitor-native.txt", 90, true
                "subprocess", "SubprocessProbe", "subprocess-native.txt", 120, true
                "encoder", "EncoderNative", "encoder-native.txt", 15, false
                "prepared-scroll", "PreparedBench", "prepared-owned-scroll.csv", 60, false
            ] do
            command name {
                stage ("record " + name + " evidence") {
                    let! artifacts, reportName, dll =
                        Input.map3
                            (fun a n d -> a, n, d)
                            artifactsOption
                            (Opt.string "--name" |> Opt.def (Path.GetFileNameWithoutExtension filename))
                            (Opt.string "--dll" |> Opt.def "")

                    and! edges, headless, tall =
                        Input.map3
                            (fun e h t -> e, h, t)
                            (Opt.flag "--edges-only")
                            (Opt.flag "--headless")
                            (Opt.flag "--tall")

                    proc {
                        let report = evidence (reportName + Path.GetExtension filename)

                        if protect then
                            fresh report

                        let path =
                            if dll <> "" && artifacts = "" then
                                dll
                            else
                                binary artifacts ("tools/" + folder)

                        let args =
                            match name with
                            | "monitor" ->
                                [
                                    (if headless then "--headless"
                                     elif tall then "--native-tall"
                                     else "--native")
                                    report
                                ]
                            | "host" when edges -> [ report; "--edges" ]
                            | "prepared-scroll" -> [ "--native-scroll"; report ]
                            | _ -> [ report ]

                        hidden (path :: args) timeout None
                        Console.Write(File.ReadAllText report)
                    }
                }
            }

        command "host-summary" {
            stage "summarize input readback latency" {
                let! path = Opt.string "--report" |> Opt.def "performance/host-native-first.txt"

                proc {
                    let lines = File.ReadAllLines path
                    Console.WriteLine("Mode,Samples,MedianMs,P95Ms,MaxMs")

                    for mode in [ "poll"; "event" ] do
                        let values =
                            lines
                            |> Array.filter (fun line ->
                                line.StartsWith("input_readback," + mode + ",", StringComparison.Ordinal))
                            |> Array.map (fun line -> Double.Parse(line.Split("ms=")[1], CultureInfo.InvariantCulture))
                            |> Array.sort

                        Console.WriteLine(
                            String.Join(
                                ",",
                                [|
                                    mode
                                    string values.Length
                                    string ((values[19] + values[20]) / 2.)
                                    string values[37]
                                    string values[39]
                                |]
                            )
                        )
                }
            }
        }
    }
