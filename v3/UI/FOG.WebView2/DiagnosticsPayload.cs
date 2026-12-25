using System.Collections.Generic;

namespace FOG.WebView2;

public sealed record DiagnosticsPayload(string RootDir, Summary Summary, IReadOnlyList<CheckItem> Checks);
