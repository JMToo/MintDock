using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace PokeCatchLauncher
{
    internal static class SignedFeedTests
    {
        static void Check(bool ok,string detail){if(!ok)throw new Exception(detail);}
        static void Reject(Action action)
        {
            try{action();}catch(Exception){return;}
            throw new Exception("Invalid update was accepted");
        }
        sealed class Mock:HttpMessageHandler
        {
            readonly Func<Uri,HttpResponseMessage> handler;
            internal Mock(Func<Uri,HttpResponseMessage> f){handler=f;}
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage req,CancellationToken cancel)
            {
                Check(req.Method==HttpMethod.Get && req.Headers.Authorization==null && req.Content==null,"not anonymous read");
                return Task.FromResult(handler(req.RequestUri));
            }
        }
        static HttpResponseMessage Result(byte[] bytes) => new HttpResponseMessage(HttpStatusCode.OK){Content=new ByteArrayContent(bytes)};
        static HttpResponseMessage Move(string host)
        {
            var r=new HttpResponseMessage(HttpStatusCode.Redirect);
            r.Headers.Location=new Uri("https://"+host+"/signed");
            return r;
        }
        internal static void Run(string dir,bool live)
        {
            byte[] Read(string name)=>File.ReadAllBytes(Path.Combine(dir,name));
            var meta=Read("update.txt");var app=Read("MintDock.exe");var pack=Read("bookmarks.json");
            var feed=new SignedFeed(meta);
            Check(SignedFeed.VerifyAsset(meta,"bookmarks",pack)==feed.Revision,"wrong revision");
            Check(SignedFeed.VerifyExe(meta,app)==AssemblyName.GetAssemblyName(Path.Combine(dir,"MintDock.exe")).Version,"wrong EXE");
            Reject(()=>SignedFeed.VerifyAsset(meta,"bookmarks",app));
            Reject(()=>SignedFeed.VerifyAsset(meta,"other",pack));
            app[125]^=1; Reject(()=>SignedFeed.VerifyExe(meta,app));app[125]^=1;
            pack[127]^=1; Reject(()=>SignedFeed.VerifyAsset(meta,"bookmarks",pack));pack[127]^=1;
            var bad=(byte[])meta.Clone();bad[bad.Length-30]^=1;
            Reject(()=>new SignedFeed(bad));Reject(()=>new SignedFeed(meta.Take(47).ToArray()));
            int counter=0;
            var success=SignedFeed.Load("update.txt",8192,b=>new SignedFeed(b),CancellationToken.None,
                ()=>new Mock(uri=>{
                    counter++;
                    if(uri.Host.EndsWith(".pages.dev"))return Result(bad);
                    if(uri.Host=="github.com")return Move("release-assets.githubusercontent.com");
                    return Result(meta);
                })).GetAwaiter().GetResult();
            Check(counter==3 && success.Latest==feed.Latest,"mirror failover");
            counter=0;
            Reject(()=>SignedFeed.Load("update.txt",8192,b=>new SignedFeed(b),CancellationToken.None,
                ()=>new Mock(uri=>{counter++;return Move("invalid.example");})).GetAwaiter().GetResult());
            Check(counter==2,"unsafe redirect");
            Reject(()=>SignedFeed.Load("update.txt",200,b=>b,CancellationToken.None,()=>new Mock(uri=>Result(meta))).GetAwaiter().GetResult());
            Console.WriteLine("PASS signed production feed, executable, component, corruption, failover, redirects, bounds");
            if(live)
            {
                var current=SignedFeed.GetAsync(CancellationToken.None).GetAwaiter().GetResult();
                Check(current.Envelope.SequenceEqual(meta),"Remote manifest differs");
                foreach(bool exe in new[]{true,false})
                    Check(current.DownloadAsync(exe,CancellationToken.None).GetAwaiter().GetResult().SequenceEqual(exe?app:pack),"Live payload differs");
                Console.WriteLine("PASS live updater "+current.Latest+" r"+current.Revision);
            }
        }
    }
}
