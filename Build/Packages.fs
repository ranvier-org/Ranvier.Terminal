module Build.Packages

open System
open System.IO
open System.Text.Json
open System.Xml.Linq
open Ranvier.Build

let ids =
    [
        "Ranvier.Terminal.Core"
        "Ranvier.Terminal.Css"
        "Ranvier.Terminal.View"
        "Ranvier.Terminal"
        "Ranvier.Terminal.Components"
    ]

let pack =
    stage "pack and restore standalone consumers" {
        proc {
            let! ctx = Proc.context
            let feed = Path.Combine(ctx.WorkDir, "artifacts", "packages")
            Directory.CreateDirectory(feed) |> ignore

            for file in Directory.GetFiles(feed, "*.nupkg") do
                File.Delete file

            let! raw =
                cmd $"dotnet msbuild src/Ranvier.Terminal/Ranvier.Terminal.fsproj -getProperty:Version"
                |> Proc.text

            let version = raw.Trim()

            for trace in [ "false"; "true" ] do
                let suffix, artifacts =
                    if trace = "true" then
                        ".Traced", "artifacts/pack-build-traced"
                    else
                        "", "artifacts/pack-build"

                for id in ids do
                    do!
                        cmd
                            $"dotnet pack src/{id}/{id}.fsproj -c Release -p:RanvierTrace={trace} --output {feed} --artifacts-path {artifacts}"
                        |> Proc.run

                    if not (File.Exists(Path.Combine(feed, id + suffix + "." + version + ".nupkg"))) then
                        failwith ("Missing " + id + suffix + " " + version)

            if Directory.GetFiles(feed, "*.nupkg").Length <> 10 then
                failwith "Expected ten packages"

            for trace in [ "false"; "true" ] do
                let suffix = if trace = "true" then ".Traced" else ""

                let consumer =
                    Path.Combine(Path.GetTempPath(), "terminal-package-" + Guid.NewGuid().ToString("N"))

                Directory.CreateDirectory consumer |> ignore

                try
                    do!
                        cmd
                            $"dotnet new console --language F# --framework net10.0 --no-restore --name Consumer -o {consumer}"
                        |> Proc.run

                    let project = Path.Combine(consumer, "Consumer.fsproj")
                    let doc = XDocument.Load project
                    let group = XElement(XName.Get "ItemGroup")

                    for id in [ "Ranvier.Terminal"; "Ranvier.Terminal.Components" ] do
                        let reference =
                            XElement(
                                XName.Get "PackageReference",
                                XAttribute(XName.Get "Include", id + suffix),
                                XAttribute(XName.Get "Version", "[" + version + "]")
                            )

                        group.Add reference

                    doc.Root.Add group
                    doc.Save project

                    let content =
                        File.ReadAllText(Path.Combine(ctx.WorkDir, "Build/Consumer.fs.in")).Replace("__TRACE__", trace)

                    File.WriteAllText(Path.Combine(consumer, "Program.fs"), content)
                    let config = Path.Combine(consumer, "NuGet.Config")

                    let xml =
                        File
                            .ReadAllText(Path.Combine(ctx.WorkDir, "Build/Consumer.config.in"))
                            .Replace("__FEED__", Security.SecurityElement.Escape feed)

                    File.WriteAllText(config, xml)
                    let packages = Path.Combine(consumer, "packages")

                    do!
                        cmd $"dotnet restore {project} --no-http-cache --packages {packages} --configfile {config}"
                        |> Proc.run

                    use assets =
                        JsonDocument.Parse(File.ReadAllBytes(Path.Combine(consumer, "obj/project.assets.json")))

                    for lib in assets.RootElement.GetProperty("libraries").EnumerateObject() do
                        let id = lib.Name.Split('/')[0]

                        if
                            id.StartsWith("Ranvier", StringComparison.OrdinalIgnoreCase)
                            && id.EndsWith(".Traced", StringComparison.OrdinalIgnoreCase) <> (trace = "true")
                        then
                            failwith ("Mixed traced/untraced dependency " + lib.Name)

                    do! cmd $"dotnet run --project {project} -c Release --no-restore" |> Proc.run
                finally
                    Directory.Delete(consumer, true)
        }
    }
