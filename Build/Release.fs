module Build.Release

open System
open System.IO
open Ranvier.Build

let commands =
    command "publish-artifacts" {
        stage "validate and publish the downloaded packages" {
            let! directory = Opt.string "--directory" |> Opt.def "packages"
            and! dry = Opt.flag "--dry-run"
            and! exportVersion = Opt.flag "--write-github-env"

            proc {
                let! ctx = Proc.context
                let folder = Path.GetFullPath(directory, ctx.WorkDir)

                let files =
                    Directory.GetFiles(folder, "*.nupkg", SearchOption.AllDirectories)
                    |> Array.map (fun f -> Path.GetRelativePath(folder, f))
                    |> Array.sort
                    |> List.ofArray

                if files.IsEmpty then
                    failwith ("No package artifacts in " + folder)

                let! versionText =
                    cmd $"dotnet msbuild src/Ranvier.Terminal/Ranvier.Terminal.fsproj -getProperty:Version"
                    |> Proc.text

                let version = versionText.Trim()

                let ids =
                    [
                        for suffix in [ ""; ".Traced" ] do
                            for id in
                                [
                                    "Ranvier.Terminal.Core"
                                    "Ranvier.Terminal.Css"
                                    "Ranvier.Terminal.View"
                                    "Ranvier.Terminal.Components"
                                    "Ranvier.Terminal"
                                ] -> id + suffix
                    ]

                let expected = ids |> List.map (fun id -> id + "." + version + ".nupkg")

                if List.sort expected <> files then
                    failwith ("Unexpected packages: " + String.concat ", " files)

                if exportVersion then
                    let path = Environment.GetEnvironmentVariable "GITHUB_ENV"

                    if String.IsNullOrWhiteSpace path then
                        failwith "GITHUB_ENV is required to export the release version."

                    File.AppendAllText(path, "VERSION=" + version + "\n")

                for file in expected do
                    if dry then
                        ctx.WriteLine file
                    else
                        let key = Environment.GetEnvironmentVariable "NUGET_API_KEY"

                        if String.IsNullOrWhiteSpace key then
                            failwith "NUGET_API_KEY is required for publishing."

                        do!
                            Cmd.exec
                                "dotnet"
                                [
                                    "nuget"
                                    "push"
                                    Path.Combine(folder, file)
                                    "--source"
                                    "https://api.nuget.org/v3/index.json"
                                    "--skip-duplicate"
                                    "--api-key"
                                ]
                            |> Cmd.secretArg key
                            |> Proc.run
            }
        }
    }
