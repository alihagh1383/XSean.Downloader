using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;

namespace MrX.Downloader;

public class DownloadTask
{
    private DownloadTask()
    {
    }

    private HttpClient Client { get; set; } = null!;
    private HttpResponseMessage InitResponseMessage { get; set; }

    private Uri Uri { get; init; } = null!;
    private IWebProxy? Proxy { get; set; } = HttpClient.DefaultProxy;

    private string? SaveName { get; set; } = null!;

    private bool ParallelDownload { get; set; } = false;
    private bool ParallelDownloadSupport { get; set; } = false;
    private int ParallelPartCount { get; set; } = 5;
    private long[] ParallelPartsSize { get; set; }
    private long[] ParallelPartsStart { get; set; }
    private long[] ParallelPartsEnd { get; set; }
    private bool CanResume { get; set; }
    private string[] PartFiles { get; set; }
    private long[] DownloadedPartBytes { get; set; }
    private long MaxBytesPerSecond { get; set; } = -1;

    /// <summary>
    /// ( PartNumber, TotalBytes, DownloadedBytes, FromByte, ToByte, speed )
    /// </summary>
    public Action<int, long, long, long, long, double>? Report = (PartNumber, TotalBytes, DownloadedBytes, FromByte, ToByte, speed) => Console.WriteLine($"{PartNumber} Is {Math.Round(speed / 1024 / 1024, 2),5} MB/s {DownloadedBytes} Of {TotalBytes} Is From {FromByte} To {ToByte}");

    /// <summary>
    /// ( log ) 
    /// </summary>
    public Action<string>? Log = s => Console.WriteLine(s);

    private long FileSize { get; set; }

    public static async Task<DownloadTask> Create(DownloadWant want)
    {
        var task = new DownloadTask { Uri = new Uri(want.Url), };
        task.MaxBytesPerSecond = want.MaxBytesPerSecond;
        if (!string.IsNullOrWhiteSpace(want.Proxy))
            task.Proxy = new WebProxy(want.Proxy);

        var handler = new HttpClientHandler { Proxy = task.Proxy };
        task.Client = new HttpClient(handler);

        task.Client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("*/*"));
        task.Client.DefaultRequestHeaders.Host = task.Uri.Host;
        foreach (var header in want.Headers)
            task.Client.DefaultRequestHeaders.Add(header.Key, header.Value);

        await task.InitRequest();

        task.InitResponseMessage.EnsureSuccessStatusCode();

        await task.CheckFileSize();

        await task.CheckParallelSupport();

        if (want.ParallelPartCount < 1) want.ParallelPartCount = 1;
        if (want.ParallelPartedDownload && want.ParallelPartCount != 1) task.ParallelDownload = true;

        task.ParallelPartCount = task.ParallelDownload ? want.ParallelPartCount : 1;

        await task.CalcPartsSize();

        await task.MakeName(want.WantName);

        await task.CheckResume();

        want.AfterInit?.Invoke(task, task.FileSize, task.ParallelPartCount, task.ParallelPartsSize);

        task.Log?.Invoke($"Proxy: {want.Proxy}");
        task.Log?.Invoke($"Url: {task.Uri}");
        task.Log?.Invoke($"Name: {task.SaveName}");

        return task;
    }


    private async Task InitRequest()
    {
        var requestMessage = new HttpRequestMessage(HttpMethod.Head, Uri);
        InitResponseMessage = await Client.SendAsync(requestMessage);
        if (!InitResponseMessage.IsSuccessStatusCode)
        {
            InitResponseMessage.Dispose();
            InitResponseMessage = await Client.GetAsync(Uri, HttpCompletionOption.ResponseHeadersRead);
        }
    }

    private async Task CheckParallelSupport()
    {
        ParallelDownloadSupport = false;
        if (FileSize == -1) return;
        if (!InitResponseMessage.Headers.AcceptRanges.Contains("bytes")) return;
        using var request = new HttpRequestMessage(HttpMethod.Get, Uri);
        request.Headers.Range = new RangeHeaderValue(0, 1);
        using var response = await Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);
        ParallelDownloadSupport = response is { StatusCode: HttpStatusCode.PartialContent, Content.Headers.ContentRange: not null };
    }

    private Task MakeName(string? wantName)
    {
        SaveName ??= wantName;
        SaveName ??= InitResponseMessage.Content.Headers.ContentDisposition?.FileName?.Trim('"');
        SaveName ??= Path.GetFileName(Uri.ToString());
        return Task.CompletedTask;
    }

    private Task CheckFileSize()
    {
        FileSize = InitResponseMessage.Content.Headers.ContentRange?.Length ?? InitResponseMessage.Content.Headers.ContentLength ?? -1;
        return Task.CompletedTask;
    }

    private Task CalcPartsSize()
    {
        ParallelPartsSize = new long[ParallelPartCount];
        ParallelPartsStart = new long[ParallelPartCount];
        ParallelPartsEnd = new long[ParallelPartCount];

        if (FileSize == -1)
        {
            ParallelPartsSize[0] = -1;
            ParallelPartsStart[0] = 0;
            ParallelPartsEnd[0] = -1;
            return Task.CompletedTask;
        }

        var partsSize = FileSize / ParallelPartCount;

        for (var i = 0; i < ParallelPartCount; i++)
        {
            var startByte = i * partsSize;
            var endByte = (i == ParallelPartCount - 1) ? FileSize - 1 : (startByte + partsSize - 1);
            ParallelPartsStart[i] = startByte;
            ParallelPartsEnd[i] = endByte;
            ParallelPartsSize[i] = endByte - startByte + 1;
        }

        return Task.CompletedTask;
    }

    private Task CheckResume()
    {
        PartFiles = new string[ParallelPartCount];
        DownloadedPartBytes = new long[ParallelPartCount];

        for (var i = 0; i < ParallelPartCount; i++)
        {
            var partPath = $"{SaveName}.part{i}";
            PartFiles[i] = partPath;

            if (!File.Exists(partPath))
                continue;

            var length = new FileInfo(partPath).Length;
            var expected = ParallelPartsSize[i];

            if (expected != -1 && length > expected)
                throw new InvalidOperationException("Corrupted part file");

            DownloadedPartBytes[i] = ParallelDownloadSupport ? length : 0;
        }

        CanResume = true;
        return Task.CompletedTask;
    }

    public async Task Download(CancellationToken ct = default)
    {
        _availableBytesMaxSpeed = MaxBytesPerSecond;

        if (InitResponseMessage.RequestMessage != null)
            foreach (var header in InitResponseMessage.RequestMessage.Headers)
                Log?.Invoke($"Header  :> {header.Key}: {string.Join(',', header.Value)}");
        foreach (var header in InitResponseMessage.Headers)
            Log?.Invoke($"Header <:  {header.Key}: {string.Join(',', header.Value)}");


        var tasks = new List<Task>();
        Log?.Invoke($"Downloading {ParallelPartCount} Parts");
        for (var i = 0; i < ParallelPartCount; i++)
        {
            tasks.Add(DownloadPartAsync(i, ct));
        }

        await Task.WhenAll(tasks);
        await using var output = new FileStream(SaveName!, FileMode.Create, FileAccess.Write, FileShare.None);

        for (var i = 0; i < ParallelPartCount; i++)
        {
            await using var part = new FileStream(
                PartFiles[i],
                FileMode.Open,
                FileAccess.Read);

            await part.CopyToAsync(output, ct);
            part.Close();
            File.Delete(PartFiles[i]);
        }
    }

    private async Task DownloadPartAsync(int index, CancellationToken ct)
    {
        var bytesDownloaded = DownloadedPartBytes[index];

        while (true)
        {
            try
            {
                if (ParallelPartsSize[index] != -1 &&
                    DownloadedPartBytes[index] >= ParallelPartsSize[index])
                    return;

                var start = ParallelPartsStart[index] + bytesDownloaded;
                var end = ParallelPartsEnd[index];
                if(start >= end) return;
                using var request = new HttpRequestMessage(HttpMethod.Get, Uri);

                if (start <= end || end == -1)
                    request.Headers.Range =
                        end == -1
                            ? new RangeHeaderValue(start,
                                null)
                            : new RangeHeaderValue(start,
                                end);


                using var response = await Client.SendAsync(request,
                    HttpCompletionOption.ResponseHeadersRead,
                    ct);

                response.EnsureSuccessStatusCode();

                await using var stream = await response.Content.ReadAsStreamAsync(ct);
                await using var file = new FileStream(
                    PartFiles[index],
                    FileMode.Append,
                    FileAccess.Write,
                    FileShare.None,
                    bufferSize: 81920,
                    useAsync: true);

                bytesDownloaded = file.Length;

                var stopwatch = Stopwatch.StartNew();
                long lastDownloadedBytes = 0;
                double lastUpdateTime = 0;

                int bytesRead;
                var buffer = new byte[1024 * 1024];
                while ((bytesRead = await stream.ReadAsync(buffer, ct).AsTask().WaitAsync(TimeSpan.FromSeconds(30), ct)) > 0)
                {
                    await ConsumeBandwidthAsync(bytesRead, ct);

                    await file.WriteAsync(buffer.AsMemory(0, bytesRead), ct);
                    bytesDownloaded += bytesRead;

                    var elapsedTime = stopwatch.Elapsed.TotalSeconds;
                    if (!(elapsedTime - lastUpdateTime >= 1)) continue;
                    var downloadSpeed = (bytesDownloaded - lastDownloadedBytes) / (elapsedTime - lastUpdateTime);
                    Report?.Invoke(index, ParallelPartsSize[index], bytesDownloaded, ParallelPartsStart[index], ParallelPartsEnd[index], downloadSpeed);
                    lastDownloadedBytes = bytesDownloaded;
                    lastUpdateTime = elapsedTime;
                }

                Report?.Invoke(index, ParallelPartsSize[index], bytesDownloaded, ParallelPartsStart[index], ParallelPartsEnd[index], 0);
                return;
            }
            catch (Exception e)
            {
                Log?.Invoke($"ERROR {e.Message}");
            }
        }
    }

    private long _availableBytesMaxSpeed;
    private readonly object _lockMaxSpeed = new();
    private readonly Stopwatch _bucketWatchMaxSpeed = Stopwatch.StartNew();

    private async Task ConsumeBandwidthAsync(int bytes, CancellationToken ct)
    {
        if (MaxBytesPerSecond < 0) return;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            lock (_lockMaxSpeed)
            {
                var elapsed = _bucketWatchMaxSpeed.Elapsed.TotalSeconds;
                if (elapsed >= 1)
                {
                    var refill = (long)(elapsed * MaxBytesPerSecond);
                    _availableBytesMaxSpeed = Math.Min(MaxBytesPerSecond, _availableBytesMaxSpeed + refill);
                    _bucketWatchMaxSpeed.Restart();
                }

                if (_availableBytesMaxSpeed >= bytes)
                {
                    _availableBytesMaxSpeed -= bytes;
                    return;
                }
            }

            await Task.Delay(10, ct); // small wait before retry
        }
    }
}