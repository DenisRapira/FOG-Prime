using System.Net.NetworkInformation;

namespace FOG.Agent;

public sealed record NetworkAdapterInfo(string Name, string Description, NetworkInterfaceType Type, OperationalStatus Status, string Id = "", string ConnectionSignature = "", bool? HasGateway = null);
