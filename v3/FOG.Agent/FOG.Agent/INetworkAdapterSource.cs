using System.Collections.Generic;

namespace FOG.Agent;

public interface INetworkAdapterSource
{
	IReadOnlyCollection<NetworkAdapterInfo> GetAdapters();
}
