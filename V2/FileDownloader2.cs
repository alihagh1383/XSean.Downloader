#!/usr/bin/env dotnet

#: package ShellProgressBar@5.2.0
#: package System.CommandLine@2.0.2
#: property PublishAot=false
#: project Downloader

using System.CommandLine;
using System.CommandLine.Invocation;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using ShellProgressBar;
using MrX.Downloader;

RootCommand rootCommand = new(description: "A custom downloader");

Option<string> urlOption = new("Url", ["--url", "-u"])
{
    Description = "The URL to download",
    Required = true,
};
rootCommand.Options.Add(urlOption);

Option<string> nameOption = new("DownloadName", ["--name", "-o"])
{
    Description = "The name to save the downloaded file as"
};
rootCommand.Options.Add(nameOption);

Option<string> proxyOption = new("Proxy", ["--proxy"])
{
    Description = "The proxy server to use for the download"
};
rootCommand.Options.Add(proxyOption);

Option<string[]> headersOption = new("Header", ["--header", "-H"])
{
    Description = "Headers to include in the request",
    Arity = ArgumentArity.ZeroOrMore,
    AllowMultipleArgumentsPerToken = true,
};
rootCommand.Options.Add(headersOption);

Option<int> parallelPartsCountOption = new("parallelPartsCount", ["--parallel-parts-count", "-ppc"])
{
    Description = "Number of parallel parts to download",
    DefaultValueFactory = _ => 5
};
rootCommand.Options.Add(parallelPartsCountOption);

Option<int> speedLimitOption = new("speedLimit", ["--speed-limit", "-sl"])
{
    Description = "Max Speed Of Downlaod",
    DefaultValueFactory = _ => -1
};
rootCommand.Options.Add(speedLimitOption);

var Parse = rootCommand.Parse(args);

var sourceURL = Parse.GetRequiredValue(urlOption);
var saveName = Parse.GetValue(nameOption);
var proxy = Parse.GetValue(proxyOption);
var headers = Parse.GetValue(headersOption);
var partsCount = Parse.GetValue(parallelPartsCountOption);
var speedLimit = Parse.GetValue(speedLimitOption);

var down = new DownloadWant()
{
    Url = sourceURL.ToString(),
    Proxy = proxy,
    ParallelPartedDownload = true,
    ParallelPartCount = partsCount,
    Headers = [.. headers?.Select(p => { var s = p.Split(": ", 2); return new KeyValuePair<string, string>(s[0], s[1]); }) ?? []],
    WantName = saveName,
    MaxBytesPerSecond = speedLimit
};

var Option = new ProgressBarOptions
{
    ForegroundColor = ConsoleColor.Magenta,
    ForegroundColorDone = ConsoleColor.DarkGreen,
    BackgroundColor = null,
    // BackgroundCharacter = '\u2593',
    ShowEstimatedDuration = false,
    DisplayTimeInRealTime = true,
    ProgressBarOnBottom = false,
    DisableBottomPercentage = false,
    DenseProgressBar = false,
    CollapseWhenFinished = false
};
var pbar = new ProgressBar(1000, "Downloading", ConsoleColor.DarkBlue);
IProgress<float>[] bars;
ChildProgressBar[] cbars;
float[] reports;
double[] speeds;
float[] downloadeds;
long totalSize;
down.AfterInit = (task, total, count, sizes) =>
{
    bars = new IProgress<float>[count];
    cbars = new ChildProgressBar[count];
    reports = new float[count];
    speeds = new double[count];
    downloadeds = new float[count];
    totalSize = total;
    for (int i = 0; i < count; i++)
    {
        ChildProgressBar progressBar = pbar.Spawn(1000, "Connecting", Option);
        cbars[i] = progressBar;
        bars[i] = progressBar.AsProgress<float>();
    }

    task.Report = (PartNumber, TotalBytes, DownloadedBytes, FromByte, ToByte, speed) =>
    {
        bars[PartNumber].Report(reports[PartNumber] = (float)DownloadedBytes / (float)TotalBytes);
        cbars[PartNumber].Message = $"{PartNumber} Is {speeds[PartNumber] = Math.Round(speed / 1024 / 1024, 2),5} MB/s {downloadeds[PartNumber] = DownloadedBytes / 1024f / 1024f:n2}MB Of {TotalBytes / 1024f / 1024f:n2}MB Is From {FromByte} To {ToByte} byte";
        pbar.AsProgress<float>().Report(reports.Sum() / partsCount);
        pbar.Message = $"{Math.Round(speeds.Sum(), 2),5} MB/s {downloadeds.Sum():n2}MB Of {totalSize / 1024 / 1024:n2}MB";
    };
    task.Log = (l) => pbar.WriteLine(l);
};

var download = await DownloadTask.Create(down);
await download.Download();