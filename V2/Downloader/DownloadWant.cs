using System.Net;

namespace MrX.Downloader
{
    public class DownloadWant
    {
        public string Url { get; set; } = null!;
        public bool ParallelPartedDownload { get; set; } = true;
        public int ParallelPartCount { get; set; } = 5;
        public string? WantName { get; set; }
        public string? Proxy { get; set; }
        public long MaxBytesPerSecond {get;set;} =-1; 
        public List<KeyValuePair<string, string>> Headers { get; set; } = [];

        /// <summary>
        /// ( totalBytes, partCounts, partsSize ) 
        /// </summary>
        public Action<DownloadTask,long, int, long[]>? AfterInit;

     
    }
}