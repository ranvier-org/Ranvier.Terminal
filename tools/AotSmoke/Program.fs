module Ranvier.Terminal.AotSmoke

open System
open Ranvier
open Ranvier.Terminal
open Ranvier.Terminal.Components
open Ranvier.Terminal.Css
open Ranvier.Terminal.View
open Ranvier.Terminal.View.Dsl

let private check condition message =
    if not condition then
        Console.Error.WriteLine("AotSmoke failed: " + message)
        exit 1

[<EntryPoint>]
let main _ =
    use graph = new Graph()
    let options = graph.Run(fun () -> createSignal [| "a", "Alpha"; "b", "Beta" |])
    let selected = graph.Run(fun () -> createSignal (Some "a"))
    let textSig = graph.Run(fun () -> createSignal "aot-ready")
    let outBuf = OutputBuffer.create 40 6 32
    OutputBuffer.feedText "line-1\u001b[6n\u001b[18t\n" outBuf
    let snapSig = graph.Run(fun () -> createSignal (OutputBuffer.snapshot 0 outBuf))

    let mounted =
        View.mount graph (fun () ->
            let dd, popup =
                Select.single
                    [ Css.width (Css.cells 16) ]
                    [ Css.border Single ]
                    "Select..."
                    3
                    options
                    selected

            let root =
                column [ Css.width (Css.flex 1); Css.height (Css.flex 1) ] {
                    Figlet.banner [] Figlet.compact (fun () -> 40) (fun () -> "OK")
                    TaskStatus.create [] (fun _ -> []) 10 (fun () -> 0) (fun () -> TaskStatus.Determinate 0.75)
                    Widgets.input [ Css.width (Css.cells 16) ] textSig
                    dd
                    OutputView.display [ Css.height (Css.cells 3) ] snapSig
                }

            Popup.host root [| popup |])

    try
        let frame = Frame.create 60 16
        Layout.renderReactive mounted frame |> ignore
        let frames = Spinner.frames Spinner.Braille
        check (frames.Length > 0) "Spinner frames non-empty"
        let hasPct =
            frame.Cells
            |> Array.exists (fun c -> c.Glyph = "%")
        check hasPct "TaskStatus rendered percentage"
        Console.WriteLine("Ranvier.Terminal NativeAOT smoke check passed.")
        0
    finally
        View.dispose mounted
