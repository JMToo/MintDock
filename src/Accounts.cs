using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml;
using System.Xml.Linq;

namespace PokeCatchLauncher
{
    internal sealed class Account
    {
        public string Id { get; }
        public string Name { get; set; }
        public bool Keep { get; set; }
        public bool Archived { get; set; }
        public bool PublicCard { get; set; }
        public int Color { get; }

        public Account(string name, int color, bool keep = true, string id = null, bool archived = false)
        {
            Id = id == null ? Guid.NewGuid().ToString("N") : Guid.ParseExact(id, "N").ToString("N");
            Name = name;
            Color = color;
            Keep = keep;
            Archived = archived;
        }
    }

    internal sealed class AccountStore
    {
        public string Root { get; }
        public string Browsers => Path.Combine(Root, "Profiles");
        public string Config => Path.Combine(Root, "accounts.xml");
        public List<Account> All { get; } = new List<Account>();
        public IEnumerable<Account> Active => All.Where(a => !a.Archived);
        public string Folder(Account account) => Path.Combine(Browsers, account.Id);

        public AccountStore(string root) { Root = Path.GetFullPath(root); }

        public void Load()
        {
            Directory.CreateDirectory(Root);
            if (!File.Exists(Config))
            {
                if (File.Exists(Config + ".bak") || (Directory.Exists(Browsers) &&
                        Directory.EnumerateDirectories(Browsers).Any()))
                    throw new InvalidDataException("账号清单缺失，已保留原来的浏览器数据。请检查 " + Root);
                All.Add(new Account("主账号", 0));
                All.Add(new Account("小号", 1));
                Save();
                return;
            }
            var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null, MaxCharactersInDocument = 1024 * 1024 };
            using (var reader = XmlReader.Create(Config, settings))
            {
                var root = XElement.Load(reader);
                if (root.Name != "accounts" || (string)root.Attribute("version") != "1")
                    throw new InvalidDataException("无法识别的账号清单。");
                foreach (var item in root.Elements("account"))
                {
                    var acc = new Account((string)item.Attribute("name"), (int)item.Attribute("color"),
                        (bool)item.Attribute("keep"), (string)item.Attribute("id") ?? "",
                        (bool?)item.Attribute("archived") ?? false);
                    acc.PublicCard = (bool?)item.Attribute("publicCard") ?? false;
                    Validate(acc.Name);
                    if (acc.Color < 0 || acc.Color > 5 || All.Any(a => a.Id == acc.Id))
                        throw new InvalidDataException("账号清单中存在重复或无效记录。");
                    All.Add(acc);
                }
            }
        }

        public void Validate(string name, Account except = null)
        {
            if (string.IsNullOrWhiteSpace(name) || name.Length > 20 || name.Any(char.IsControl))
                throw new ArgumentException("请输入 1 至 20 个字符作为账号名称。");
            XmlConvert.VerifyXmlChars(name);
            var same = All.FirstOrDefault(a => a != except && a.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
            if (same != null) throw new ArgumentException(same.Archived
                ? "该名称已在归档中，请从账号菜单恢复或选用其他名称。" : "这个名称已在使用，请换一个。");
        }

        public void Save()
        {
            var data = new XElement("accounts", new XAttribute("version", 1),
                All.Select(a => new XElement("account", new XAttribute("id", a.Id),
                    new XAttribute("name", a.Name), new XAttribute("color", a.Color),
                    new XAttribute("keep", a.Keep), new XAttribute("archived", a.Archived),
                    a.PublicCard ? new XAttribute("publicCard", true) : null)));
            string temp = Config + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (var s = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                { data.Save(s); s.Flush(true); }
                if (File.Exists(Config)) File.Replace(temp, Config, Config + ".bak");
                else File.Move(temp, Config);
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        }
    }
}
