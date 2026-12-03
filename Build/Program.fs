module Build.Program

open System
open System.IO
open Ranvier.Build
open Ranvier.Build.Recipes
open Ranvier.Build.Tui

let build trace output =
    let extra =
        output
        |> Option.map (fun p -> [ "--artifacts-path"; p ])
        |> Option.defaultValue []

    stage "build solution" {
        cmd $"dotnet build Ranvier.Terminal.slnx -c Release -m:1 -p:NuGetAudit=false -p:RanvierTrace={trace} {extra}"
    }

let binary artifacts (folder: string) =
    let name = Path.GetFileName(folder)

    match artifacts with
    | Some path -> Path.Combine(path, "bin", name, "release", name + ".dll")
    | None -> Path.Combine(folder, "bin/Release/net10.0", name + ".dll")

let verify artifacts =
    stage "run terminal tests and headless examples" {
        stage "regression and allocation gates" {
            env "DOTNET_TieredCompilation" "0"
            let tests = binary artifacts "tests/Ranvier.Terminal.Tests"
            cmd $"dotnet {tests}"
        }

        for folder, flags in
            [
                "examples/Dashboard", [ "--headless" ]
                "examples/Showcase", [ "--verify" ]
                "examples/Utilities", [ "--verify" ]
                "examples/SystemMonitor", [ "--verify" ]
                "tools/MonitorProbe", []
            ] do
            cmd $"dotnet {binary artifacts folder} {flags}"
    }

let probes =
    stage "verify native subprocess and PTY lifecycle" {
        Probes.posix "tools/HostProbe/bin/Release/net10.0/HostProbe.dll"

        cmd $"dotnet tools/SubprocessProbe/bin/Release/net10.0/SubprocessProbe.dll subprocess-verification.txt"
    }

let docs =
    stage "documentation" {
        let! refresh = Opt.flag "--refresh-assets"

        stage "refresh diagrams and screenshots" {
            when' refresh

            stage "compile and bundle diagrams" {
                workdir "docs/live/architecture"
                cmd $"dotnet tool restore"

                if OperatingSystem.IsWindows() then
                    cmd $"cmd.exe /d /c npm ci --ignore-scripts --no-audit --no-fund"
                else
                    cmd $"npm ci --ignore-scripts --no-audit --no-fund"

                cmd
                    $"dotnet tool run fickl Architecture.fsproj --outDir generated --configuration Release --noCache --noPackageCache"

                for source, destination in [ "Architecture", "architecture"; "Showcase", "showcase" ] do
                    let banner = "/*! See architecture-licenses.txt for license notices. */"

                    cmd
                        $"node node_modules/rolldown/bin/cli.mjs generated/{source}.js --format iife --minify --banner {banner} --file ../../static/{destination}.js"
            }

            cmd $"dotnet run --project docs/tools/Previews.fsproj -c Release --artifacts-path artifacts/docs-captures"
        }

        cmd $"dotnet run --project docs/docs.fsproj -c Release --artifacts-path artifacts/docs-build -- build --strict"
    }

let traced = Some "artifacts/traced"

[<EntryPoint>]
let main argv =
    runCli argv {
        cliName "build.sh"
        description "Build and verify Ranvier.Terminal and its native hosts"
        tui
        NativeChecks.smoke
        NativeChecks.measurements
        Performance.commands
        command "build" { build "false" None }

        command "test" {
            build "false" None
            verify None
        }

        command "probes" { probes }

        command "traced" {
            build "true" traced
            verify traced
        }

        command "ci" {
            build "false" None
            verify None
            probes
            build "true" traced
            verify traced
        }

        command "pack" { Packages.pack }
        command "docs" { docs }

        command "format" {
            stage "restore tools" { cmd $"dotnet tool restore" }

            Dotnet.Stages.fantomas
                {
                    Root = Directory.GetCurrentDirectory()
                    Paths = [ "Build" ]
                    BatchMaxChars = Dotnet.DefaultBatchMaxChars
                }
        }
    }
