using System;
using System.IO;
using System.Text.Json;

namespace FOG.Agent;

internal sealed class GameFilterSettings(string path)
{
	public bool Load()
	{
		try
		{
			if (!File.Exists(path) || new FileInfo(path).Length > 32)
			{
				return false;
			}
			return JsonSerializer.Deserialize<bool>(File.ReadAllText(path));
		}
		catch (Exception ex) when ((ex is IOException || ex is UnauthorizedAccessException || ex is JsonException) ? true : false)
		{
			return false;
		}
	}

	public void Save(bool enabled)
	{
		Directory.CreateDirectory(Path.GetDirectoryName(path));
		string sourceFileName = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
		try
		{
			File.WriteAllText(sourceFileName, enabled ? "true" : "false");
			File.Move(sourceFileName, path, overwrite: true);
		}
		finally
		{
			File.Delete(sourceFileName);
		}
	}
}
