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
    // Independent of accounts and Edge. The only network input is a public repository name.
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
        internal bool Available => Latest != null && Latest > Installed;
        internal string Error { get; private set; }
        internal event Action Changed;
        internal event Action<string> Notify;

        internal LauncherUpdates(string root) : this(root,
            typeof(LauncherUpdates).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
                .FirstOrDefault(a => a.Key=="UpdateRepository")?.Value, GitHubReleases.LatestAsync) { }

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
            if (Checking) throw new InvalidOperationException("请等待本次检查完成。");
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
            if (disposed || Checking || Repository==null || (!manual && !Automatic)) return;
            Checking=true;
            Error=null;
            Changed?.Invoke();
            try
            {
                var found=await fetch(Repository,stop.Token);
                if (disposed) return;
                Latest=found;
                // Closing settings while a manual request is in flight must not swallow a future reminder.
                if (Available && announced!=Label(Latest) && (!manual || stillOpen == null || stillOpen()))
                {
                    var label=Label(Latest);
                    if (!manual) Notify?.Invoke(label);
                    announced=label;
                    try { Save(Repository,Automatic,announced); }
                    catch (InvalidOperationException) { /* Keep one reminder per session if read-only. */ }
                }
            }
            catch (OperationCanceledException) when (disposed) { }
            catch (InvalidOperationException ex) { Error=ex.Message; }
            catch (Exception) { Error="暂时无法访问 GitHub，请稍后重试。"; }
            finally
            {
                Checking=false;
                if (!disposed) Changed?.Invoke();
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
