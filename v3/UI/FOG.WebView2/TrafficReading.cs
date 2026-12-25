using System;

namespace FOG.WebView2;

internal sealed record TrafficReading(double? DownloadMbps, double? UploadMbps, string? InterfaceName, DateTimeOffset? MeasuredAt, string? NetworkKey = null);
