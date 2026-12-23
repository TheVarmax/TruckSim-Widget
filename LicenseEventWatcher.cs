using System.Net;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Net.WebSockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System;
namespace ETSOverlay;

// The server sends no entitlement state, only a wake-up for ordinary /license/check.
// All authority and the existing offline policy remain in LicenseManager.
internal sealed class LicenseEventWatcher : IDisposable
{
    readonly Func<string,Task> check;
    readonly Uri endpoint;
    readonly object gate=new();
    string token="", hardware="";
    CancellationTokenSource? active;
    bool stopped;
    public LicenseEventWatcher(string api, Func<string,Task> check){
        this.check=check; endpoint=Endpoint(api);
        NetworkChange.NetworkAvailabilityChanged+=Network;
    }
    internal static Uri Endpoint(string api){
        var uri=new Uri(api,UriKind.Absolute);
        if(!string.IsNullOrEmpty(uri.UserInfo)||uri.Query.Length>0||uri.Fragment.Length>0||uri.AbsolutePath!="/"||
           (uri.Scheme!="https" && !(uri.Scheme=="http"&&uri.IsLoopback)))throw new ArgumentException("Invalid license event origin");
        return new UriBuilder(uri){Scheme=uri.Scheme=="https"?"wss":"ws",Port=uri.IsDefaultPort?-1:uri.Port,Path="/client/license-events"}.Uri;
    }
    void Network(object? sender,NetworkAvailabilityEventArgs e){
        lock(gate){if(stopped)return;if(!e.IsAvailable){active?.Cancel();active=null;}else if(active==null)Restart();}
    }
    public void SetCredentials(string t,string h){
        lock(gate){if(stopped || (token==t&&hardware==h))return;token=t;hardware=h;Restart();}
    }
    void Restart(){
        active?.Cancel();active=null;
        if(token.Length==0||hardware.Length==0)return;
        var source=active=new CancellationTokenSource();var t=token;var h=hardware;
        _=Task.Run(async()=>{try{await Run(t,h,source.Token);}catch(OperationCanceledException){}finally{
            lock(gate){if(ReferenceEquals(active,source))active=null;source.Dispose();}
        }});
    }
    internal static int RetrySeconds(int failures, bool unavailable)=>unavailable?300:Math.Min(120,2<<(Math.Clamp(failures,0,6)));
    async Task Run(string t,string h,CancellationToken cancel){
        using var http=new HttpMessageInvoker(new SocketsHttpHandler{AllowAutoRedirect=false,UseCookies=false});
        int failures=0;
        while(!cancel.IsCancellationRequested){
            bool unavailable=false;var since=Environment.TickCount64;
            try{
                using var ws=new ClientWebSocket();
                ws.Options.CollectHttpResponseDetails=true;
                ws.Options.KeepAliveInterval=TimeSpan.FromMinutes(2);
                ws.Options.SetRequestHeader("X-Device-Token",t);
                ws.Options.SetRequestHeader("X-Hardware-Hash",h);
                using(var connect=CancellationTokenSource.CreateLinkedTokenSource(cancel)){
                    connect.CancelAfter(TimeSpan.FromSeconds(15));
                    try{await ws.ConnectAsync(endpoint,http,connect.Token).ConfigureAwait(false);}
                    catch(WebSocketException){
                        // No stream on an older deployment: don't hammer it. Auth failures might be a missed revocation.
                        unavailable=ws.HttpStatusCode is HttpStatusCode.NotFound or HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized or HttpStatusCode.TooManyRequests;
                        if(ws.HttpStatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden){cancel.ThrowIfCancellationRequested();await check(t);}
                        throw;
                    }
                }
                // Connection first, then reconcile: covers admin writes during disconnection/handshake.
                cancel.ThrowIfCancellationRequested();await check(t);
                var buf=new byte[32];var r=await ws.ReceiveAsync(buf.AsMemory(),cancel);
                if(r.MessageType==WebSocketMessageType.Text&&r.EndOfMessage&&buf.AsSpan(0,r.Count).SequenceEqual("revalidate"u8)){
                    cancel.ThrowIfCancellationRequested();await check(t);
                }
            }catch(OperationCanceledException)when(cancel.IsCancellationRequested){break;}
             catch(Exception){/* transient: normal timer still reconciles. Never log credentials. */}
            if(Environment.TickCount64-since>60_000)failures=0;
            int seconds=RetrySeconds(failures,unavailable);failures=Math.Min(6,failures+1);
            await Task.Delay(TimeSpan.FromMilliseconds(seconds*1000+Random.Shared.Next(200,1500)),cancel);
        }
    }
    public void Dispose(){
        lock(gate){if(stopped)return;stopped=true;NetworkChange.NetworkAvailabilityChanged-=Network;active?.Cancel();active=null;token=hardware="";}
    }
}
