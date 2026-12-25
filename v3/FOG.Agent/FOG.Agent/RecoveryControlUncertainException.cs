using System;
using System.IO;

namespace FOG.Agent;

internal sealed class RecoveryControlUncertainException : IOException
{
	public RecoveryControlUncertainException(Exception inner)
		: base("Native stage acknowledgement lost; channel closed and native expiry requested.", inner)
	{
	}
}
