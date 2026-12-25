using System.Collections.Generic;

namespace FOG.WebView2;

public sealed record PrimePayload(string Status, string Title, string Message, int Progress, DiagnosticsPayload? Diagnostics, IReadOnlyList<CheckItem> DiscordChecks, bool GameFilterEnabled = false, bool GameFilterBusy = false, bool CanStop = false);
