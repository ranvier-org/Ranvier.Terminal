module Build.Probes

open System
open System.Text
open System.Threading
open Ranvier.Terminal
open Ranvier.Build

let hostProbe (dll: string) mouse =
    use deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15.))
    let flag = if mouse then "--posix-hover" else "--posix-mouse-off"

    let spec =
        { Subprocess.command "dotnet" [ dll; flag ] with
            Mode = PosixPseudoTerminal(72, 16)
        }

    let session = Subprocess.start spec deadline.Token
    let output = StringBuilder()

    let read () =
        let ready = (session.WaitToRead deadline.Token).GetAwaiter().GetResult()

        if ready then
            for chunk in session.Drain 65536 do
                output.Append(Encoding.ASCII.GetString(chunk.Bytes)) |> ignore

        ready

    let waitFor token =
        while not (output.ToString().Contains(token: string)) do
            if not (read ()) then
                failwith ("Missing " + token + " in " + output.ToString())

    try
        waitFor "viewport=72x16"
        session.Resize 58 12
        waitFor "viewport=58x12"

        session.Write (Encoding.ASCII.GetBytes("\u001b[<35;2;1M")) deadline.Token
        |> fun t -> t.GetAwaiter().GetResult()

        if not mouse then
            session.Write [| 3uy |] deadline.Token |> fun t -> t.GetAwaiter().GetResult()

        while read () do
            ()

        if session.Exit.GetAwaiter().GetResult() <> 0 then
            failwith (output.ToString())

        for token in [ "1003h"; "1003l"; "1006h"; "1006l" ] do
            if output.ToString().Contains("\u001b[?" + token) <> mouse then
                failwith ("Unexpected mouse mode in " + output.ToString())
    finally
        session.Close().GetAwaiter().GetResult()

let posix dll =
    stage "verify native PTY viewport and hover" {
        when' (not (OperatingSystem.IsWindows()))

        proc {
            hostProbe dll true
            hostProbe dll false
        }
    }

let smoke cols rows seconds (args: string list) =
    use timeout = new CancellationTokenSource(TimeSpan.FromSeconds(float seconds))

    let spec =
        { Subprocess.command "dotnet" args with
            Mode = PosixPseudoTerminal(cols, rows)
        }

    let session = Subprocess.start spec timeout.Token
    let output = StringBuilder()

    try
        while session.WaitToRead(timeout.Token).GetAwaiter().GetResult() do
            for chunk in session.Drain 65536 do
                output.Append(Encoding.UTF8.GetString chunk.Bytes) |> ignore

        if session.Exit.GetAwaiter().GetResult() <> 0 then
            failwith (output.ToString())
    finally
        session.Close().GetAwaiter().GetResult()
