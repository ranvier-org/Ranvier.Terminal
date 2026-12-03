module Build.Performance

open System.IO
open Ranvier.Build

let output = "tools/PerfBench/bin/Release/net10.0"
let backlog = "artifacts/backlog-baseline"
let runner path = Path.Combine(path, "PerfBench.dll")

let benchmark path file flags =
    Cmd.exec "dotnet" (runner path :: file :: flags)

let build =
    stage "build benchmark" {
        cmd $"dotnet build tools/PerfBench/PerfBench.fsproj -c Release -m:1 -p:NuGetAudit=false -p:RanvierTrace=false"
    }

let copyBaseline path =
    if Directory.Exists path then
        failwith ("Baseline snapshot already exists: " + path)

    Directory.CreateDirectory path |> ignore

    for file in Directory.EnumerateFiles(output, "*", SearchOption.AllDirectories) do
        let destination = Path.Combine(path, Path.GetRelativePath(output, file))
        Directory.CreateDirectory(Path.GetDirectoryName destination) |> ignore
        File.Copy(file, destination)

let commands =
    command "perf" {
        for name, reactive in [ "baseline", false; "backlog-baseline", true ] do
            command name {
                build

                stage "snapshot and measure baseline" {
                    let folder = if reactive then backlog else "artifacts/perf-baseline"
                    proc { copyBaseline folder }
                    benchmark folder ("artifacts/perf-" + name + ".csv") (if reactive then [ "--reactive" ] else [])
                }
            }

        command "candidate" {
            build

            stage "measure reactive candidate" {
                let! name = Opt.string "--name" |> Opt.def "candidate"
                benchmark output ("artifacts/perf-" + name + ".csv") [ "--reactive" ]
            }
        }

        command "measure" {
            build

            stage "measure full and reactive paths" {
                let! name = Opt.string "--name" |> Opt.def "latest"
                benchmark output ("artifacts/perf-" + name + "-full.csv") []
                benchmark output ("artifacts/perf-" + name + "-reactive.csv") [ "--reactive" ]
            }
        }

        for name, gaps in [ "backlog-compare", false; "backlog-gaps", true ] do
            command name {
                stage "prepare comparison" {
                    when' (not gaps)
                    build
                }

                stage "compare isolated assemblies with the same benchmark" {
                    proc { File.Copy(runner output, runner backlog, true) }

                    let runs, stem, flags =
                        if gaps then
                            [ "before-a"; "after-a"; "after-b"; "before-b" ],
                            "gaps-",
                            [ "--reactive"; "--only=output-gaps" ]
                        else
                            [ "before"; "after" ], "backlog-", [ "--reactive" ]

                    for run in runs do
                        benchmark
                            (if run.StartsWith("before") then backlog else output)
                            ("performance/" + stem + run + ".csv")
                            flags
                }
            }
    }
