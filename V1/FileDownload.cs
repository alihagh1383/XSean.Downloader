#!/usr/bin/env dotnet

#: package ShellProgressBar@5.2.0
#: package System.CommandLine@2.0.2
#: property PublishAot=false

using System.CommandLine;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Reflection.Metadata;
using ShellProgressBar;

RootCommand rootCommand = new(description: "Download Whit Aria2");
Option<string> inputOption = new("sourceURL", ["--input", "-i"]) { Required = true };
rootCommand.Options.Add(inputOption);
Option<string> outputOption = new("destinationPath", ["--output", "-o"]) { Required = false };
rootCommand.Options.Add(outputOption);
Option<string> proxyOption = new("Proxy", ["--proxy", "-p"]) { Required = false };
rootCommand.Options.Add(proxyOption);
Option<string[]> headersOption = new("Header", ["--header", "-H"]) { Arity = ArgumentArity.ZeroOrMore, AllowMultipleArgumentsPerToken = true, };
rootCommand.Options.Add(headersOption);
var Parse = rootCommand.Parse(args);

var sourceURL = Parse.GetRequiredValue(inputOption)!;
var destinationPath = Parse.GetValue(outputOption)!;
var proxy = Parse.GetValue(proxyOption);
var headers = Parse.GetValue(headersOption);

var down = DownloadManager.FromUrl(sourceURL)
                          .WhitTryNameFromServer()
                          .WhitParallelDownload();

var pbar = addPbar(down);

if (!string.IsNullOrWhiteSpace(proxy))
    down.WhitProxy(proxy);

if (!string.IsNullOrWhiteSpace(destinationPath))
{
    var path = new FileInfo(destinationPath);
    if (!String.IsNullOrWhiteSpace(path.DirectoryName))
        down.WhitOutDirectory(path.DirectoryName);
    down.WhitName(path.Name);
}

if (headers is not null)
    foreach (var header in headers)
    {
        pbar.WriteLine(header);
        down.WhitHeader(header);
    }

await down.DownloadAsync();

ProgressBar addPbar(DownloadSettings down)
{

    var options = new ProgressBarOptions
    {
        ProgressBarOnBottom = true,
    };
    using var pbar = new ProgressBar(1, "Download", options);


    var downOptions = new ProgressBarOptions
    {
        ForegroundColor = ConsoleColor.Yellow,
        ForegroundColorDone = ConsoleColor.DarkGreen,
        BackgroundColor = ConsoleColor.DarkGray,
        BackgroundCharacter = '\u2593',
        ShowEstimatedDuration = false,
        DisplayTimeInRealTime = true,
        ProgressBarOnBottom = false,
        DisableBottomPercentage = false,
        DenseProgressBar = false,
        CollapseWhenFinished = false
    };
    pbar.Tick("Downloading");
    IProgress<float>[] bars = new IProgress<float>[down.ParallelPartsCount];
    ChildProgressBar[] cbars = new ChildProgressBar[down.ParallelPartsCount];

    for (int i = 0; i < down.ParallelPartsCount; i++)
    {
        using ChildProgressBar progressBar = pbar.Spawn(10000, "Downloading", downOptions);
        cbars[i] = progressBar;
        bars[i] = progressBar.AsProgress<float>();
    }

    down.Report = (setings, PartNumber, TotalBytes, DownloadedBytes, FromByte, ToByte, speed) =>
    {
        bars[PartNumber].Report((float)DownloadedBytes / (float)TotalBytes);
        cbars[PartNumber].Message = $"{PartNumber} Is {Math.Round(speed, 2),5} MB/s {DownloadedBytes} Of {TotalBytes} Is From {FromByte} To {ToByte}";
    };
    return pbar;
}


public static class DownloadManager
{

    public static DownloadSettings FromUrl(string Url) => FromUrl(new Uri(Url));
    public static DownloadSettings FromUrl(Uri Url) => new() { Url = Url };

    public static DownloadSettings WhitName(this DownloadSettings downloadSetting, string name, bool tryServer = false, bool tryUrl = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        downloadSetting.Name = name;
        downloadSetting.TryGetNameFromServer = tryServer;
        downloadSetting.TryGetNameFromUrl = tryUrl;
        return downloadSetting;
    }

    public static DownloadSettings WhitProxy(this DownloadSettings downloadSetting, string proxy)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(proxy);
        downloadSetting.Proxy = new WebProxy(proxy);
        return downloadSetting;
    }
    public static DownloadSettings WhitHeader(this DownloadSettings downloadSetting, string header)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(header);
        if (header.Split(": ", 2).Count() != 2)
            throw new ArgumentException("Header not tow part by (: )");
        downloadSetting.Headers.Add(header);
        return downloadSetting;
    }
    public static DownloadSettings WhitOutDirectory(this DownloadSettings downloadSetting, string dir)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dir);
        if (!Directory.Exists(dir))
            Directory.CreateDirectory(dir);
        downloadSetting.OutputDir = dir;
        return downloadSetting;
    }
    public static DownloadSettings WhitTryNameFromServer(this DownloadSettings downloadSetting, bool enable = true)
    {
        downloadSetting.TryGetNameFromServer = enable;
        return downloadSetting;
    }
    public static DownloadSettings WhitTryNameFromUrl(this DownloadSettings downloadSetting, bool enable = true)
    {
        downloadSetting.TryGetNameFromUrl = enable;
        return downloadSetting;
    }
    public static DownloadSettings WhitParallelDownload(this DownloadSettings downloadSetting, bool enable = true)
    {
        downloadSetting.ParallelDownload = enable;
        return downloadSetting;
    }
    public static async Task DownloadAsync(this DownloadSettings downloadSetting)
    {
        HttpClientHandler clientHandler = new();
        if (downloadSetting.Proxy is not null)
            clientHandler.Proxy = downloadSetting.Proxy;

        HttpClient nameClint = new(clientHandler);
        var response = await nameClint.GetAsync(downloadSetting.Url, HttpCompletionOption.ResponseHeadersRead);

        // Calc Name
        var name = downloadSetting.TryGetNameFromServer
            ? response.Content.Headers.ContentDisposition?.FileName is not null
                ? Path.Combine(Directory.GetCurrentDirectory(), response.Content.Headers.ContentDisposition?.FileName!)
                : null
            : null;

        if (!string.IsNullOrWhiteSpace(name))
            downloadSetting.Name = name;
        else if (downloadSetting.TryGetNameFromUrl)
            downloadSetting.Name = Path.Combine(Directory.GetCurrentDirectory(), Path.GetFileName(downloadSetting.Url.ToString()));
        if (!string.IsNullOrWhiteSpace(downloadSetting.Name))
            downloadSetting.Name =$"Download_{new FileInfo(Path.GetTempFileName()).Name}";

        // Calc Parts
        var contentHeaders = response.Content.Headers;
        var contentLength = contentHeaders.ContentRange?.Length ?? contentHeaders.ContentLength ?? -1;
        int numParts = downloadSetting.ParallelDownload ? downloadSetting.ParallelPartsCount : 1;
        long partSize = contentLength / numParts;
        var downloadTasks = new Task[numParts];
        var tempFilePath = downloadSetting.Name! + ".temp";

        if (contentLength != -1)
        {
            // Run Parts
            for (int i = 0; i < numParts; i++)
            {
                var startByte = (i * partSize);
                var endByte = (i == numParts - 1) ? contentLength - 1 : (startByte + partSize - 1);
                downloadTasks[i] = DownloadPartAsync(downloadSetting, nameClint, downloadSetting.Url.ToString(), tempFilePath, startByte, endByte, i);
            }
            await Task.WhenAll(downloadTasks);
            // Mix Parts
            using var finalFileStream = new FileStream(Path.Combine(downloadSetting.OutputDir ?? "", downloadSetting.Name!), FileMode.Create, FileAccess.Write);
            for (int i = 0; i < numParts; i++)
            {
                var partFilePath = $"{tempFilePath}.part{i}";
                using var partFileStream = new FileStream(partFilePath, FileMode.Open, FileAccess.Read);
                await partFileStream.CopyToAsync(finalFileStream);
                finalFileStream.Flush();
                File.Delete(partFilePath);
            }
        }
        else
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, downloadSetting.Url.ToString());
            foreach (var header in downloadSetting.Headers.Select(p => p.Split(": ", 2, StringSplitOptions.RemoveEmptyEntries)))
                request.Headers.Add(header[0], header[1]);
            response = await nameClint.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);
            using var fileStream = new FileStream(Path.Combine(downloadSetting.OutputDir ?? "", downloadSetting.Name!), FileMode.Create, FileAccess.Write);
            var contentStream = await response.Content.ReadAsStreamAsync();
            var stopwatch = Stopwatch.StartNew();
            long bytesDownloaded = 0;
            long lastDownloadedBytes = 0;
            double lastUpdateTime = 0;
            int bytesRead;
            var buffer = new byte[1024 * 1024];
            var pos = 0;
            while ((bytesRead = await contentStream.ReadAsync(buffer)) > 0)
            {
                fileStream.Write(buffer, 0, bytesRead);
                bytesDownloaded += bytesRead;
                double elapsedTime = stopwatch.Elapsed.TotalSeconds;
                if (elapsedTime - lastUpdateTime >= 1)
                {
                    var downloadSpeed = (bytesDownloaded - lastDownloadedBytes) / (elapsedTime - lastUpdateTime);
                    var downloadSpeedMb = downloadSpeed / (1024 * 1024);
                    downloadSetting.Report.Invoke(downloadSetting, 0, -1, pos, 0, -1, downloadSpeedMb);
                    lastDownloadedBytes = bytesDownloaded;
                    lastUpdateTime = elapsedTime;
                }
            }
            await fileStream.FlushAsync();
            fileStream.Close();
            downloadSetting.Report.Invoke(downloadSetting, 0, -1, pos, 0, -1, 0);
        }
    }
    static async Task DownloadPartAsync(DownloadSettings downloadSettings, HttpClient client, string sourceURL, string tempFilePath, long startByte, long endByte, int partNumber)
    {
        var partFilePath = $"{tempFilePath}.part{partNumber}";

        var info = new FileInfo(partFilePath);
        var pos = info.Exists ? info.Length : 0;
        using var request = new HttpRequestMessage(HttpMethod.Get, sourceURL);
        foreach (var header in downloadSettings.Headers.Select(p => p.Split(": ", 2, StringSplitOptions.RemoveEmptyEntries)))
        {
            request.Headers.Add(header[0], header[1]);
        }
        request.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(startByte + pos, endByte);
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);

        using var fileStream = new FileStream(partFilePath, FileMode.OpenOrCreate, FileAccess.Write);
        var contentStream = await response.Content.ReadAsStreamAsync();

        var stopwatch = Stopwatch.StartNew();
        long bytesDownloaded = 0;
        long lastDownloadedBytes = 0;
        double lastUpdateTime = 0;

        int bytesRead;
        var totalLength = endByte - startByte + 1;
        var buffer = new byte[1024 * 1024];

        fileStream.Seek(pos, SeekOrigin.Begin);
        while ((bytesRead = await contentStream.ReadAsync(buffer)) > 0)
        {
            // if (pos + bytesRead >= totalLength)
            //     bytesRead = (int)(bytesRead - (pos + bytesRead - totalLength));

            fileStream.Write(buffer, 0, bytesRead);
            pos += bytesRead;

            bytesDownloaded += bytesRead;
            double elapsedTime = stopwatch.Elapsed.TotalSeconds;
            if (elapsedTime - lastUpdateTime >= 1)
            {
                var downloadSpeed = (bytesDownloaded - lastDownloadedBytes) / (elapsedTime - lastUpdateTime);
                var downloadSpeedMb = downloadSpeed / (1024 * 1024);
                downloadSettings.Report.Invoke(downloadSettings, partNumber, totalLength, pos, startByte, endByte, downloadSpeedMb);
                lastDownloadedBytes = bytesDownloaded;
                lastUpdateTime = elapsedTime;
            }


            if (pos >= totalLength)
                break;
        }
        await fileStream.FlushAsync();
        fileStream.Close();
        downloadSettings.Report.Invoke(downloadSettings, partNumber, totalLength, pos, startByte, endByte, 0);
    }
}
public class DownloadSettings
{
    internal Uri Url { get; set; } = null!;
    internal string? Name { get; set; } = null!;
    internal bool TryGetNameFromServer { get; set; } = true;
    internal bool TryGetNameFromUrl { get; set; } = true;
    internal string? OutputDir { get; set; } = null!;
    internal WebProxy? Proxy { get; set; }
    internal List<string> Headers { get; set; } = [];
    internal bool ParallelDownload { get; set; } = true;
    internal int ParallelPartsCount { get; set; } = 6;
    /// <summary>
    /// (PartNumber, TotalBytes, DownloadedBytes, FromByte, ToByte, speed)
    /// </summary>
    internal Action<DownloadSettings, int, long, long, long, long, double> Report = (setings, PartNumber, TotalBytes, DownloadedBytes, FromByte, ToByte, speed) => System.Console.WriteLine($"{PartNumber} {Math.Round(DownloadedBytes / 1024f / 1024f),4}/{$"{Math.Round(TotalBytes / 1024f / 1024f)}Mg".PadRight(6)} > {Math.Round(FromByte / 1024f / 1024f),4}-{$"{Math.Round(ToByte / 1024f / 1024f)}".PadRight(4)} {Math.Round(speed, 2)}Mg/s");
    internal Action<string> Log = (log) => System.Console.WriteLine(log);
}

