module Build.Probes

open System
open System.Diagnostics
open System.IO
open System.Security.Cryptography
open System.Text
open System.Threading
open Ranvier.Build

let private fixture =
    lazy
        let source = Path.GetFullPath("Build/pty-fixture.c")
        let hash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes source))
        let folder = Directory.CreateDirectory(".artifacts/pty-fixture").FullName

        let binary =
            Path.Combine(folder, Runtime.InteropServices.RuntimeInformation.RuntimeIdentifier + "-" + hash)

        if not (File.Exists binary) then
            let temp = binary + "-" + Guid.NewGuid().ToString("N")

            try
                let start = ProcessStartInfo("cc", UseShellExecute = false)

                for arg in [ "-std=c11"; "-Wall"; "-Wextra"; "-Werror"; source; "-o"; temp; "-lutil" ] do
                    start.ArgumentList.Add arg

                use compiler = Process.Start start
                compiler.WaitForExit()

                if compiler.ExitCode <> 0 then
                    failwith "Could not build the controlling PTY fixture."

                try
                    File.Move(temp, binary)
                with :? IOException when File.Exists binary ->
                    ()
            finally
                if File.Exists temp then
                    File.Delete temp

        binary

let private run cols rows seconds (args: string list) exercise =
    let start =
        ProcessStartInfo(
            fixture.Value,
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true
        )

    for arg in [ string cols; string rows; "dotnet" ] @ args do
        start.ArgumentList.Add arg

    use child = Process.Start start
    use deadline = new CancellationTokenSource(TimeSpan.FromSeconds(float seconds))
    let output = StringBuilder()
    let buffer = Array.zeroCreate<char> 8192

    let read () =
        let n =
            child.StandardOutput.ReadAsync(buffer.AsMemory(), deadline.Token).AsTask().GetAwaiter().GetResult()

        output.Append(buffer, 0, n) |> ignore
        n > 0

    let expect (token: string) =
        while not (output.ToString().Contains token) do
            if not (read ()) then
                failwith ("Missing " + token + " in " + output.ToString())

    let send (command: string) =
        child.StandardInput.WriteLine command
        child.StandardInput.Flush()

    try
        exercise expect send

        while read () do
            ()

        child.WaitForExitAsync(deadline.Token).GetAwaiter().GetResult()

        if child.ExitCode <> 0 then
            failwith (output.ToString())

        output.ToString()
    finally
        if not child.HasExited then
            child.Kill(true)
            child.WaitForExit()

let hostProbe dll mouse =
    let mode = if mouse then "--posix-hover" else "--posix-mouse-off"

    let output =
        run 72 16 15 [ dll; mode ] (fun expect send ->
            expect "viewport=72x16"
            send "resize 58 12"
            expect "viewport=58x12"
            send ("bytes " + Convert.ToHexString(Encoding.ASCII.GetBytes("\u001b[<35;2;1M")))

            if not mouse then
                send "bytes 03")

    for token in [ "1003h"; "1003l"; "1006h"; "1006l" ] do
        if output.Contains("\u001b[?" + token) <> mouse then
            failwith ("Unexpected mouse mode in " + output)

let posix dll =
    stage "verify native PTY viewport and hover" {
        when' (not (OperatingSystem.IsWindows()))

        proc {
            hostProbe dll true
            hostProbe dll false
        }
    }

let smoke cols rows seconds args =
    run cols rows seconds args (fun _ _ -> ()) |> ignore
