module Build.Captures

open System
open System.IO
open System.Text.Json
open System.Text.RegularExpressions
open Ranvier.Build

type Cell =
    {
        Glyph: string
        Foreground: string
        Background: string
        Width: int
    }

type Frame =
    {
        Width: int
        Height: int
        Cells: Cell array
    }

let read (path: string) =
    use document = JsonDocument.Parse(File.ReadAllBytes path)
    let d = document.RootElement

    let frame =
        {
            Width = d.GetProperty("Width").GetInt32()
            Height = d.GetProperty("Height").GetInt32()
            Cells =
                d.GetProperty("Cells").EnumerateArray()
                |> Seq.map (fun c ->
                    {
                        Glyph = c.GetProperty("Glyph").GetString()
                        Foreground = c.GetProperty("Foreground").GetString()
                        Background = c.GetProperty("Background").GetString()
                        Width = c.GetProperty("Width").GetInt32()
                    })
                |> Seq.toArray
        }

    if
        frame.Width < 1
        || frame.Height < 1
        || frame.Cells.Length <> frame.Width * frame.Height
        || Path.GetFileName(path)
           <> "monitor-" + string frame.Width + "x" + string frame.Height + ".json"
    then
        failwith ("Invalid capture dimensions in " + path)

    frame

let clock frame =
    if frame.Height < 2 then
        None
    else
        [ 1 .. frame.Width - 9 ]
        |> List.tryPick (fun x ->
            let i = frame.Width + x

            if
                frame.Cells[i - 1].Glyph = "┤"
                && frame.Cells[i + 8].Glyph = "├"
                && Regex.IsMatch(
                    String.concat "" [ for n in i .. i + 7 -> frame.Cells[n].Glyph ],
                    @"^(?:[01][0-9]|2[0-3]):[0-5][0-9]:[0-5][0-9]$"
                )
            then
                Some i
            else
                None)

let compareFile name before after visible =
    let clockIndex = clock before
    let ignoreClock = clockIndex = clock after
    let counts = Array.zeroCreate<int> 4
    let mutable changed, clocks, hidden = 0, 0, 0
    let fields = [| "Glyph"; "Foreground"; "Background"; "Width" |]

    for i in 0 .. before.Cells.Length - 1 do
        let a, b = before.Cells[i], after.Cells[i]
        let details = ResizeArray<string>()

        let values c =
            [| c.Glyph; c.Foreground; c.Background; string c.Width |]

        let left, right = values a, values b

        for k in 0..3 do
            if left[k] <> right[k] then
                if k = 0 && ignoreClock && Option.exists (fun n -> i >= n && i < n + 8) clockIndex then
                    clocks <- clocks + 1
                elif
                    visible
                    && a.Glyph = b.Glyph
                    && ((k = 1 && a.Glyph = " ") || (k = 2 && a.Glyph = "█"))
                then
                    hidden <- hidden + 1
                else
                    counts[k] <- counts[k] + 1
                    details.Add(fields[k] + " '" + left[k] + "' -> '" + right[k] + "'")

        if details.Count > 0 then
            changed <- changed + 1

            if changed <= 8 then
                Console.WriteLine(
                    name
                    + " row "
                    + string (1 + i / before.Width)
                    + " column "
                    + string (1 + i % before.Width)
                    + "  "
                    + String.Join(", ", details)
                )

    let summary =
        Array.map2 (fun k n -> k + "=" + string n) fields counts |> String.concat ", "

    Console.WriteLine(
        name
        + " "
        + string changed
        + "/"
        + string before.Cells.Length
        + " cells differ ("
        + summary
        + "); "
        + string clocks
        + " clock digit changes and "
        + string hidden
        + " invisible color changes ignored."
    )

    changed = 0

let commands =
    command "captures" {
        command "compare" {
            stage "compare monitor cell captures" {
                let! reference = Opt.string "--reference"
                and! candidate = Opt.string "--candidate"
                and! visible = Opt.flag "--visible-only"

                proc {
                    let files dir =
                        Directory.GetFiles(dir, "monitor-*.json")
                        |> Array.map Path.GetFileName
                        |> Array.sort

                    let expected = files reference

                    if expected.Length = 0 || expected <> files candidate then
                        failwith "Capture sets must be nonempty with matching names"

                    let outcomes =
                        expected
                        |> Array.map (fun file ->
                            compareFile
                                file
                                (read (Path.Combine(reference, file)))
                                (read (Path.Combine(candidate, file)))
                                visible)

                    if Array.contains false outcomes then
                        failwith "Monitor captures differ"
                }
            }
        }

        command "render" {
            stage "render monitor cells to PNG" {
                let! input = Opt.string "--input"
                and! output = Opt.string "--output"
                cmd $"dotnet run --project tools/MonitorCapture -c Release -- {input} {output}"
            }
        }
    }
