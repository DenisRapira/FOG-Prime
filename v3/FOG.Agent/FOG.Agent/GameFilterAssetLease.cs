using System;
using System.Collections.Generic;
using System.IO;

namespace FOG.Agent;

internal sealed class GameFilterAssetLease : IDisposable
{
	private readonly List<FileStream> _files = new List<FileStream>();

	public static GameFilterAssetLease Acquire(string runtime)
	{
		GameFilterAssetLease gameFilterAssetLease = new GameFilterAssetLease();
		try
		{
			string[] array = new string[4] { "game-ipset.txt", "game-exclude.txt", "ACTIVE_GAME_UDP.bin", "tls_clienthello_www_sferum_ru.bin" };
			foreach (string path in array)
			{
				gameFilterAssetLease._files.Add(File.Open(Path.Combine(runtime, path), FileMode.Open, FileAccess.Read, FileShare.Read));
			}
			return gameFilterAssetLease;
		}
		catch
		{
			gameFilterAssetLease.Dispose();
			throw;
		}
	}

	public void Dispose()
	{
		foreach (FileStream file in _files)
		{
			file.Dispose();
		}
	}
}
