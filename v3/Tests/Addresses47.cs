using FOG.Agent;
using FOG.Protocol;
using FOG.WebView2;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Security.Authentication;

internal static partial class Home47
{
    private sealed class CountedBody(byte[] data) : MemoryStream(data)
    {
        public long BytesRead;
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer,CancellationToken cancel=default)
        {
            int read=await base.ReadAsync(buffer,cancel);
            BytesRead+=read;
            return read;
        }
    }

    private static async Task Addresses()
    {
        using var request=DomainCommand.CreateRequest("web.telegram.org");
        using var other=DomainCommand.CreateRequest("other.test");
        Check(request.Method==HttpMethod.Get && other.Method==HttpMethod.Head && !request.Headers.Any() &&
            !other.Headers.Any() && request.RequestUri!.PathAndQuery=="/","explicit Telegram GET; other addresses HEAD without identifiers");
        foreach(var (title,expected,code) in new (string,bool,int)[]{
            ("Telegram Web",true,200),("Login",false,200),("Telegram Web",false,302),("Telegram Web",false,503)
        })
        {
            using var response=new HttpResponseMessage((HttpStatusCode)code)
            {
                Content=new StringContent("<!DOCTYPE html><html><head><title>"+title+"</title></head></html>",Encoding.UTF8,"text/html")
            };
            Check(await DomainCommand.IsStartPage(response,default)==expected,"starter page "+title+" "+code);
        }
        using var raw=new CountedBody(Encoding.UTF8.GetBytes(new string(' ',9000)+"<html><title>Telegram</title>"));
        using var large=new HttpResponseMessage(HttpStatusCode.OK){Content=new StreamContent(raw)};
        large.Content.Headers.ContentType=new("text/html");
        Check(!await DomainCommand.IsStartPage(large,default) && raw.BytesRead==8192 && !raw.CanRead,"bounded HTML check ignores tail");
        Check(AddressWindow.StatusFor(AddressCheck.Page).Contains("Чаты не проверялись"),"no chat claim");
        foreach(var family in new[]{"dns","dns-missing","dns-refused","dns-timeout","tcp","tls","tls-rejected",
            "auth","redirect","forbidden","method","rate-limit","server","response","timeout"})
            Check(DomainCommand.Code(family)!=AddressCheck.Inconclusive,"manual stage "+family);
        var publicFirst=IPAddress.Parse("2001:4860:4860::8888");
        var ipv4=IPAddress.Parse("1.1.1.1");
        Check(DomainConnector.Candidates([publicFirst,publicFirst,IPAddress.Parse("2001:4860:4860::8844"),ipv4])
            .SequenceEqual([publicFirst,ipv4]),"second address prefers the other family");
        Check(DomainConnector.Candidates([ipv4,ipv4]).Length==1,"one address no duplicate");
    }
}
