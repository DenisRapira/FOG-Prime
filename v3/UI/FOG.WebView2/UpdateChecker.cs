using System;
using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;

namespace FOG.WebView2;

public sealed class UpdateChecker : IDisposable
{
	private sealed record GitHubRelease([property: JsonPropertyName("tag_name")] string TagName, [property: JsonPropertyName("html_url")] string HtmlUrl, bool Draft, bool Prerelease);

	private static readonly Uri LatestReleaseEndpoint = new Uri("https://api.github.com/repos/DenisRapira/FOG-Prime/releases/latest");

	private const int MaximumResponseBytes = 131072;

	private readonly HttpClient _httpClient;

	public UpdateChecker()
		: this(new HttpClientHandler
		{
			AllowAutoRedirect = false
		})
	{
	}

	internal UpdateChecker(HttpMessageHandler handler)
	{
		_httpClient = new HttpClient(handler)
		{
			Timeout = TimeSpan.FromSeconds(6L)
		};
	}

	public async Task<ReleaseUpdate?> CheckAsync(string currentVersion, CancellationToken cancellationToken)
	{
		using CancellationTokenSource deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
		deadline.CancelAfter(TimeSpan.FromSeconds(6L));
		cancellationToken = deadline.Token;
		using HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Get, LatestReleaseEndpoint);
		request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
		request.Headers.UserAgent.ParseAdd("FOG-Prime-Update-Check");
		request.Headers.Add("X-GitHub-Api-Version", "2022-11-28");
		using HttpResponseMessage response = await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
		response.EnsureSuccessStatusCode();
		if (response.Content.Headers.ContentLength > 131072)
		{
			throw new InvalidDataException("Release response is too large.");
		}
		ReleaseUpdate result;
		await using (Stream stream = await response.Content.ReadAsStreamAsync(cancellationToken))
		{
			using MemoryStream body = new MemoryStream();
			byte[] buffer = new byte[8192];
			int num;
			while ((num = await stream.ReadAsync(buffer, cancellationToken)) != 0)
			{
				if (body.Length + num > 131072)
				{
					throw new InvalidDataException("Release response is too large.");
				}
				body.Write(buffer, 0, num);
			}
			GitHubRelease gitHubRelease = JsonSerializer.Deserialize<GitHubRelease>(body.GetBuffer().AsSpan(0, checked((int)body.Length)), new JsonSerializerOptions(JsonSerializerDefaults.Web));
			result = (((object)gitHubRelease != null && !gitHubRelease.Draft && !gitHubRelease.Prerelease && !string.IsNullOrWhiteSpace(gitHubRelease.TagName) && IsNewerVersion(gitHubRelease.TagName, currentVersion) && Uri.TryCreate(gitHubRelease.HtmlUrl, UriKind.Absolute, out Uri result2) && IsTrustedReleaseUri(result2)) ? new ReleaseUpdate(gitHubRelease.TagName.TrimStart(new char[2] { 'v', 'V' }), result2) : null);
		}
		return result;
	}

	public static bool IsNewerVersion(string candidate, string current)
	{
		if (TryParseVersion(candidate, out Version version) && TryParseVersion(current, out Version version2))
		{
			return version > version2;
		}
		return false;
	}

	public static bool IsTrustedReleaseUri(Uri uri)
	{
		if (uri.Scheme == Uri.UriSchemeHttps && uri.IsDefaultPort && string.IsNullOrEmpty(uri.UserInfo) && uri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase))
		{
			return uri.AbsolutePath.StartsWith("/DenisRapira/FOG-Prime/releases/", StringComparison.OrdinalIgnoreCase);
		}
		return false;
	}

	private static bool TryParseVersion(string value, out Version version)
	{
		string text = value.Trim().TrimStart(new char[2] { 'v', 'V' });
		int num = text.IndexOfAny(new char[2] { '-', '+' });
		if (num >= 0)
		{
			text = text.Substring(0, num);
		}
		return Version.TryParse(text, out version);
	}

	public void Dispose()
	{
		_httpClient.Dispose();
	}
}
