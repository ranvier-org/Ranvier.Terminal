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

let assets =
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

let docs =
    stage "documentation" {
        let! refresh = Opt.flag "--refresh-assets"

        stage "refresh diagrams and screenshots" {
            when' refresh

            assets

            cmd $"dotnet run --project docs/tools/Previews.fsproj -c Release --artifacts-path artifacts/docs-captures"
        }

        cmd $"dotnet run --project docs/docs.fsproj -c Release --artifacts-path artifacts/docs-build -- build --strict"
    }

let traced = Some "artifacts/traced"

let run argv =
    runCli argv {
        cliName "build.sh"
        description "Build and verify Ranvier.Terminal and its native hosts"
        tui
        Release.commands
        NativeChecks.smoke
        Development.commands
        NativeChecks.measurements
        Performance.commands
        Captures.commands

        command "verify" {
            stage "verify untraced solution and examples" {
                let! path = Opt.stringOption "--artifacts-path"
                build "false" path
                verify path
            }
        }

        for name, flag in [ "prepared", "--prepared"; "slow-writer", "--slow-writer" ] do
            command name {
                stage ("verify " + name) {
                    cmd $"dotnet run --project tests/Ranvier.Terminal.Tests -c Release -- {flag}"
                }
            }

        command "figlet-stages" {
            stage "measure FIGlet preparation and presentation" {
                let! libraries = Opt.stringOption "--lib-dir"

                let flags =
                    libraries
                    |> Option.map (fun path -> "-p:BenchmarkLibraryDir=" + Path.GetFullPath path)
                    |> Option.toList

                cmd $"dotnet run --project tools/FigletStages -c Release {flags}"
            }
        }

        command "verify-posix" {
            stage "verify PTY and subprocess lifecycle on POSIX" {
                let! name = Opt.string "--name" |> Opt.def "subprocess-posix-linux"
                let path = "artifacts/posix-verification"
                let report = Path.GetFullPath("performance/" + name + ".txt")
                let file folder = binary (Some path) folder
                proc { NativeChecks.fresh report }
                build "false" (Some path)
                Cmd.exec "dotnet" [ file "tests/Ranvier.Terminal.Tests" ]
                Probes.posix (file "tools/HostProbe")
                Cmd.exec "dotnet" [ file "tools/SubprocessProbe"; report ]
                proc { Console.Write(File.ReadAllText report) }

                if OperatingSystem.IsLinux() then
                    Cmd.exec "dotnet" [ file "tools/SubprocessProbe"; "--verify-ignored-sigchld" ]

                Cmd.exec "dotnet" [ file "examples/Utilities"; "--verify" ]

                cmd
                    $"dotnet test Ranvier.Terminal.slnx -c Release --no-build --artifacts-path {path} -p:NuGetAudit=false -p:RanvierTrace=false"
            }
        }

        command "aot-smoke" {
            stage "publish and execute reflection-free smoke test" {
                cmd
                    $"dotnet publish tools/AotSmoke/AotSmoke.fsproj -c Release -p:PublishAot=true -p:NuGetAudit=false -o artifacts/aot-smoke"

                let exe =
                    if OperatingSystem.IsWindows() then
                        "AotSmoke.exe"
                    else
                        "AotSmoke"

                Cmd.exec (Path.GetFullPath(Path.Combine("artifacts", "aot-smoke", exe))) []
            }
        }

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
        command "docs-assets" { assets }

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

[<EntryPoint>]
let main (argv: string array) =
    if argv.Length >= 3 && argv[0] = "--hidden-dotnet" then
        NativeChecks.loggedChild argv[1] argv[2..]
    else
        run argv
