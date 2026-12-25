namespace FOG.Protocol;

// Local exit codes, never a remote URL or server-provided description.
public enum AddressCheck
{
    Responded=0, Invalid=2, Unavailable=3, Inconclusive=4, Dns=5, Tcp=6, Tls=7,
    Login=8, Redirect=9, Forbidden=10, Unsupported=11, Later=12, Server=13,
    Unexpected=14, Page=15, MissingName=16, DnsTimeout=17, Refused=18,
    TimedOut=19, TlsRejected=20
}
