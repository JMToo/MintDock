using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Xml;
using System.Xml.Linq;

namespace PokeCatchLauncher
{
    // Checks contain no account, game or browser data.
    internal sealed class LauncherUpdates : IDisposable
    {
        private readonly string file;
        private readonly Func<string,CancellationToken,Task<Version>> fetch;
        private readonly CancellationTokenSource stop = new CancellationTokenSource();
        private string announced;
        private bool disposed;

        internal static readonly Version Installed = typeof(LauncherUpdates).Assembly.GetName().Version;
        internal static readonly TimeSpan CheckInterval = TimeSpan.FromMinutes(30);
        internal static string Label(Version v) => "v" + v.ToString(v.Revision > 0 ? 4 : 3);
        internal string Repository { get; private set; }
        internal bool Pinned { get; }
        internal bool Automatic { get; private set; } = true;
        internal bool Checking { get; private set; }
        internal Version Latest { get; private set; }
        internal bool Signed { get; }
        internal bool ApplicationAvailable => Latest != null && Latest > Installed;
        internal bool ComponentAvailable => Feed!=null && Feed.Minimum<=Installed && Feed.Revision>LocalRevision;
        internal bool Available => ApplicationAvailable || ComponentAvailable;
        internal int LocalRevision { get; private set; } = BookmarkUpdates.EmbeddedRevision;
        internal SignedFeed Feed { get; private set; }
        internal bool Installing { get; private set; }
        internal bool Restarting { get; private set; }
        internal string Progress { get; private set; }
        internal string UpdateLabel => ApplicationAvailable ? "发现新版 "+Label(Latest) : "同步组件 r"+Feed?.Revision+" 可更新";
        internal string ActionLabel => ApplicationAvailable ? "更新并重启" : "立即更新";
        internal string Description => ApplicationAvailable ? Feed?.AppNotes : Feed?.SyncNotes;
        internal Func<Task> BeforeInstall { get; set; }
        internal event Action InstalledApp;
        internal event Action Resume;
        internal Func<CancellationToken,Task<SignedFeed>> ReadFeed = SignedFeed.GetAsync;
        internal string Error { get; private set; }
        internal event Action Changed;
        internal event Action<string> Notify;

        internal LauncherUpdates(string root) : this(root,
            typeof(LauncherUpdates).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
                .FirstOrDefault(a => a.Key=="UpdateRepository")?.Value, GitHubReleases.LatestAsync)
        {
            Signed=Pinned && string.Equals(Repository,SignedFeed.Repository,StringComparison.OrdinalIgnoreCase);
            if(Signed) LocalRevision=BookmarkUpdates.Revision;
        }

        internal LauncherUpdates(string root,string embedded,Func<string,CancellationToken,Task<Version>> fetch)
        {
            file=Path.Combine(root,"updates.xml");
            this.fetch=fetch;
            Repository=GitHubReleases.Normalize(embedded);
            Pinned=Repository!=null;
            if (!File.Exists(file)) return;
            try
            {
                var options=new XmlReaderSettings {DtdProcessing=DtdProcessing.Prohibit,XmlResolver=null,MaxCharactersInDocument=2048};
                using (var reader=XmlReader.Create(file,options))
                {
                    var xml=XElement.Load(reader);
                    if (xml.Name!="updates") throw new InvalidDataException();
                    Automatic=(bool?)xml.Attribute("automatic") ?? true;
                    var saved=GitHubReleases.Normalize((string)xml.Attribute("repository"));
                    if (!Pinned) Repository=saved;
                    if (string.Equals(Repository,saved,StringComparison.OrdinalIgnoreCase))
                        announced=(string)xml.Attribute("announced");
                }
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException ||
                ex is XmlException || ex is FormatException || ex is InvalidDataException)
            {
                Automatic=false;
                Error="更新设置无法读取，请重新保存。";
            }
        }

        private void Save(string repository,bool automatic,string seen)
        {
            var xml=new XElement("updates",new XAttribute("automatic",automatic),
                new XAttribute("repository",repository??""),new XAttribute("announced",seen??""));
            string tmp=file+"."+Guid.NewGuid().ToString("N")+".tmp";
            try
            {
                xml.Save(tmp);
                if (File.Exists(file)) File.Replace(tmp,file,null);
                else File.Move(tmp,file);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                throw new InvalidOperationException("更新设置保存失败，请检查本机数据目录的写入权限。",ex);
            }
            finally
            {
                try { if (File.Exists(tmp)) File.Delete(tmp); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }

        internal void Configure(string input,bool automatic)
        {
            if (Checking || Installing) throw new InvalidOperationException("请等待本次更新完成。");
            string repo=Pinned?Repository:GitHubReleases.Normalize(input);
            if (!Pinned && repo==null && !string.IsNullOrWhiteSpace(input))
                throw new InvalidOperationException("请填写 GitHub 公开仓库地址，如 https://github.com/用户名/仓库名。");
            bool changed=!string.Equals(repo,Repository,StringComparison.OrdinalIgnoreCase);
            Save(repo,automatic,changed?null:announced);
            if (changed) { Latest=null; announced=null; }
            Repository=repo;
            Automatic=automatic;
            Error=null;
            Changed?.Invoke();
        }

        // All callers run on the WPF dispatcher so a tray click shares any in-flight check.
        internal async Task CheckAsync(bool manual, Func<bool> stillOpen = null)
        {
            if (disposed || Checking || Installing || Repository==null || (!manual && !Automatic)) return;
            Checking=true;
            Error=null;
            Progress=null;
            Changed?.Invoke();
            try
            {
                var feed=Signed ? await ReadFeed(stop.Token) : null;
                var found=feed?.Latest ?? await fetch(Repository,stop.Token);
                if (disposed) return;
                Feed=feed;
                if(Signed) LocalRevision=BookmarkUpdates.Revision;
                Latest=found;
                // Closing settings while a manual request is in flight must not swallow a future reminder.
                var label=ApplicationAvailable?Label(Latest):"sync-"+feed?.Revision;
                if (Available && announced!=label && (!manual || stillOpen == null || stillOpen()))
                {
                    if (!manual) Notify?.Invoke(label);
                    announced=label;
                    try { Save(Repository,Automatic,announced); }
                    catch (InvalidOperationException) { /* Keep one reminder per session if read-only. */ }
                }
            }
            catch (OperationCanceledException) when (disposed) { }
            catch (InvalidOperationException ex) { Error=ex.Message; }
            catch (Exception) { Error="暂时无法核对更新，请稍后重试。"; }
            finally
            {
                Checking=false;
                if (!disposed) Changed?.Invoke();
            }
        }

        void Report(string message)
        {
            Progress=message;
            Changed?.Invoke();
        }
        internal async Task InstallAsync()
        {
            if(!Signed || disposed || Installing || Checking || !Available || Feed==null) return;
            var snapshot=Feed;
            bool app=ApplicationAvailable;
            Error=null;
            Installing=true;
            try
            {
                Report(app?"正在下载并验证启动器…":"正在下载并验证同步组件…");
                var bytes=await snapshot.DownloadAsync(app,stop.Token);
                if(disposed) return;
                Report("等待数据同步和助手接收完成…");
                if(app && BeforeInstall!=null) await BeforeInstall();
                if(disposed) return;
                if(app)
                {
                    Report("正在备份启动器，即将重启…");
                    await Task.Run(()=>SelfUpdate.Begin(snapshot.Envelope,bytes));
                    Restarting=true;
                    InstalledApp?.Invoke();
                }
                else
                {
                    await Task.Run(()=>BookmarkUpdates.Install(snapshot.Envelope,bytes));
                    LocalRevision=BookmarkUpdates.Revision;
                    Report("同步组件已更新至 r"+LocalRevision+"。请保存游戏，关闭对应账号的专用 Edge，再从启动器打开并同步。");
                }
            }
            catch(OperationCanceledException) when(disposed) { }
            catch(Exception e)
            {
                Progress=null;
                Error=e is InvalidOperationException || e is System.IO.InvalidDataException ? e.Message :
                    "未能完成更新，已保留原版。请确认所在文件夹可写、磁盘空间充足，再重试。";
            }
            finally
            {
                Installing=false;
                if(!Restarting) Resume?.Invoke();
                if(!disposed) Changed?.Invoke();
            }
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed=true;
            stop.Cancel();
            stop.Dispose();
        }
    }
}
