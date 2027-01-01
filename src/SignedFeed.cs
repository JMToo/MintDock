using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace PokeCatchLauncher
{
    // Signature covers every field including both artifact hashes. No server-supplied
    // file names, commands, download paths or executable arguments are accepted.
    internal sealed class SignedFeed
    {
        internal const string Repository="JMToo/MintDock";
        const string Primary="https://pokecatch-boxsync.pages.dev/mintdock/";
        const string Backup="https://github.com/JMToo/MintDock/releases/latest/download/";
        const string Modulus="xWQr5RTBPB/XHzRqyH6Owj4A+F6VaCMJalRtDvHqw3rq2oosmQiJCQkOZj1s2MJfMwt6cS+NbLVhOXb4dnFR2kBry5Q4288AESuC6q+1XTcImaa/JXdY6DP1tk0Nby699aTfbuwj6eCltOdF1ibGCbviEnEW/LrDR3rNbCeLvntbdqf9I+MUGcJ9TYQ7TNb25Zhvgu1dqNhPn9dLeZjO26U3UDpl69IKzJT1xrK+oJ2RDItJBoSRmmdLbWMLDjad+hxMtbixLi/s+e1dF1y6/rYucCE/NppEYamrXUobzsOERAI/HPFNIruZzKdJPzH5O6heP29DwcAUbIERalqPtXdeQfhYQ9MINIFVK6kogmx+/CKIpQAUvfBLE2ewQTgWWbNOv0NfE7subiGI8stPL7BnQt9eYVdCfOqHgmmIbjhF9EL4LX1flR0IaoAZ84/s5EKuxZEDUs/Z7JAJbzKsTkM87FPwfSjpfh8gQVCz1XiQNGzZT7BSRxDwCo7NnOKF";
        internal const int MaxEnvelope=8192, MaxSync=128*1024, MaxApp=24*1024*1024;
        static readonly UTF8Encoding Utf8=new UTF8Encoding(false,true);
        internal readonly byte[] Envelope;
        internal readonly Version Latest, Minimum;
        internal readonly int Revision;
        internal readonly string AppNotes, SyncNotes;
        readonly string appHash, syncHash;
        readonly int appLength, syncLength;

        static void Require(bool test)
        {
            if(!test) throw new InvalidDataException("更新包签名或内容有误，已保留当前版本。");
        }
        static int Number(string s,int max)
        {
            Require(Regex.IsMatch(s,@"\A[1-9][0-9]{0,8}\z") && int.TryParse(s,out _) && int.Parse(s)<=max);
            return int.Parse(s);
        }
        static Version ParseVersion(string s)
        {
            Require(Regex.IsMatch(s,@"\A[0-9]{1,4}\.[0-9]{1,4}\.[0-9]{1,4}\z"));
            return new Version(s+".0");
        }
        static string Note(string s)
        {
            string note=Utf8.GetString(Convert.FromBase64String(s));
            Require(note.Length>0 && note.Length<=160 && !Regex.IsMatch(note,@"[\p{Cc}\p{Cf}]"));
            return note;
        }
        internal SignedFeed(byte[] bytes)
        {
            Require(bytes!=null && bytes.Length<=MaxEnvelope);
            Envelope=(byte[])bytes.Clone();
            string text=Utf8.GetString(Envelope);
            var f=text.Split('\n');
            Require(f.Length==11 && f[0]=="MintDock/JMToo/1" && f[10].Length==512);
            var sig=Convert.FromBase64String(f[10]);
            using(var rsa=RSA.Create())
            {
                rsa.ImportParameters(new RSAParameters{Modulus=Convert.FromBase64String(Modulus), Exponent=new byte[]{1,0,1}});
                Require(rsa.VerifyData(Utf8.GetBytes(text.Substring(0,text.LastIndexOf('\n')+1)),sig,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1));
            }
            Latest=ParseVersion(f[1]);
            Revision=Number(f[2],999999999);
            Minimum=ParseVersion(f[3]);
            Require(Latest>=Minimum);
            appLength=Number(f[4],MaxApp); appHash=f[5];
            syncLength=Number(f[6],MaxSync); syncHash=f[7];
            Require(Regex.IsMatch(appHash,@"\A[A-F0-9]{64}\z") && Regex.IsMatch(syncHash,@"\A[A-F0-9]{64}\z"));
            AppNotes=Note(f[8]); SyncNotes=Note(f[9]);
        }
        void Check(bool app,byte[] payload)
        {
            Require(payload!=null && payload.Length==(app?appLength:syncLength));
            using(var sha=SHA256.Create())
                Require(BitConverter.ToString(sha.ComputeHash(payload)).Replace("-","")==(app?appHash:syncHash));
        }
        internal static int VerifyAsset(byte[] envelope,string kind,byte[] payload)
        {
            var f=new SignedFeed(envelope);
            Require(kind=="bookmarks" && f.Minimum<=LauncherUpdates.Installed);
            f.Check(false,payload);
            return f.Revision;
        }
        internal static Version VerifyExe(byte[] envelope,byte[] payload)
        {
            var f=new SignedFeed(envelope);
            f.Check(true,payload);
            return f.Latest;
        }
        internal static Task<SignedFeed> GetAsync(CancellationToken token) =>
            Load("update.txt",MaxEnvelope,b=>new SignedFeed(b),token);
        internal Task<byte[]> DownloadAsync(bool app,CancellationToken token) =>
            Load(app?"MintDock.exe":"bookmarks.json",app?appLength:syncLength,
                 b=>{Check(app,b);return b;},token);

        internal static async Task<T> Load<T>(string file,int max,Func<byte[],T> verify,CancellationToken token,Func<HttpMessageHandler> handler=null)
        {
            Exception last=null;
            foreach(string prefix in new[]{Primary,Backup})
            {
                try
                {
                    using(var client=new HttpClient(handler?.Invoke()??new HttpClientHandler
                    {AllowAutoRedirect=false,UseCookies=false,UseDefaultCredentials=false, AutomaticDecompression=DecompressionMethods.GZip|DecompressionMethods.Deflate}))
                    using(var time=CancellationTokenSource.CreateLinkedTokenSource(token))
                    {
                        time.CancelAfter(TimeSpan.FromSeconds(max<=MaxEnvelope?9:60));
                        client.DefaultRequestHeaders.UserAgent.ParseAdd("MintDock-Updater/1");
                        client.DefaultRequestHeaders.CacheControl=new System.Net.Http.Headers.CacheControlHeaderValue{NoCache=true};
                        Uri address=new Uri(prefix+file);
                        for(int hop=0;hop<5;hop++)
                        {
                            using(var res=await client.GetAsync(address,HttpCompletionOption.ResponseHeadersRead,time.Token).ConfigureAwait(false))
                            {
                                int status=(int)res.StatusCode;
                                if(prefix==Backup && (status==301 || status==302 || status==303 || status==307 || status==308))
                                {
                                    var next=new Uri(address,res.Headers.Location);
                                    Require(next.Scheme=="https" && next.IsDefaultPort && next.UserInfo.Length==0 &&
                                      (next.Host=="github.com"||next.Host=="release-assets.githubusercontent.com"||next.Host=="objects.githubusercontent.com"));
                                    address=next;
                                    continue;
                                }
                                Require(status==200 && !(res.Content.Headers.ContentLength > max));
                                using(var input=await res.Content.ReadAsStreamAsync().ConfigureAwait(false))
                                using(var cancel=time.Token.Register(()=>input.Dispose()))
                                using(var buffer=new MemoryStream())
                                {
                                    byte[] chunk=new byte[32768];
                                    int size;
                                    while((size=await input.ReadAsync(chunk,0,chunk.Length,time.Token).ConfigureAwait(false))>0)
                                    {
                                        Require(buffer.Length+size<=max);
                                        buffer.Write(chunk,0,size);
                                    }
                                    time.Token.ThrowIfCancellationRequested();
                                    return verify(buffer.ToArray());
                                }
                            }
                        }
                    }
                }
                catch(Exception ex) when(!(ex is OutOfMemoryException))
                {
                    token.ThrowIfCancellationRequested();
                    last=ex;
                }
            }
            throw new InvalidOperationException("更新源暂时无法访问或签名校验未通过，已保留当前版本。请稍后重试。",last);
        }
    }
}
