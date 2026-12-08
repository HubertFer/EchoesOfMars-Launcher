// ECHOES OF MARS · launcher (08/12/2026, pedido do criador: "um launcher que verifica a versão mais atual e aplica o
// patch de atualização de forma automática", método A: repositório público só com o launcher e os instaladores).
//
// Fluxo: lê a versão instalada (registro do instalador Inno Setup, mesmo AppId do jogo) → pergunta ao GitHub qual é o
// último release deste repositório → lê o versao.json dele → JOGAR (em dia), ATUALIZAR (patch que vale para a versão
// instalada) ou INSTALAR (instalador completo). Baixa para %LOCALAPPDATA%\EchoesOfMars\Atualizacoes\<versão>, roda o
// instalador em modo silencioso (o Windows pede permissão de administrador) e abre o jogo.
// Controle: A = botão principal, B = fechar. Teclado: Enter / Esc.
using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net;
using System.Runtime.InteropServices;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32;

namespace EchoesOfMarsLauncher
{
    static class Programa
    {
        [STAThread]
        static void Main()
        {
            ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            // --teste <arquivo>: verifica sem mostrar a janela e grava a decisão (testes do criador; não baixa nada)
            var args = Environment.GetCommandLineArgs();
            int i = Array.IndexOf(args, "--teste");
            Application.Run(new Janela(i > 0 && i + 1 < args.Length ? args[i + 1] : null));
        }
    }

    static class Config
    {
        public const string Repositorio = "HubertFer/EchoesOfMars-Launcher";
        public const string AppId = "{6E0B2C54-7C1E-4C1B-9B0E-EC40E50F0A11}_is1";
        public const string Agente = "EchoesOfMarsLauncher";
        public static readonly Version VersaoLauncher = typeof(Config).Assembly.GetName().Version;
        public static string PaginaReleases => "https://github.com/" + Repositorio + "/releases/latest";
    }

    // ---------- dados do GitHub e do versao.json ----------
    [DataContract] class Release
    {
        [DataMember(Name = "tag_name")] public string Tag;
        [DataMember(Name = "draft")] public bool Rascunho;
        [DataMember(Name = "prerelease")] public bool Previa;
        [DataMember(Name = "assets")] public Asset[] Assets;
    }
    [DataContract] class Asset
    {
        [DataMember(Name = "name")] public string Nome;
        [DataMember(Name = "browser_download_url")] public string Url;
        [DataMember(Name = "size")] public long Tamanho;
    }
    [DataContract] class Manifesto
    {
        [DataMember(Name = "versao")] public string Versao;
        [DataMember(Name = "completo")] public string[] Completo;   // instalador completo: o .exe primeiro, depois os .bin
        [DataMember(Name = "completo_versao")] public string CompletoVersao; // versão que o completo instala (pode ser anterior; o patch vem depois)
        [DataMember(Name = "patch")] public string Patch;           // instalador do patch (vazio = não há)
        [DataMember(Name = "patch_de")] public string[] PatchDe;    // versões instaladas às quais o patch se aplica
        [DataMember(Name = "launcher")] public string Launcher;     // versão do launcher publicada com este release
        [DataMember(Name = "notas")] public string Notas;
    }

    static class Json
    {
        public static T Ler<T>(string texto)
        {
            using (var ms = new MemoryStream(Encoding.UTF8.GetBytes(texto)))
                return (T)new DataContractJsonSerializer(typeof(T)).ReadObject(ms);
        }
    }

    // ---------- jogo instalado ----------
    class Instalacao
    {
        public string Pasta;
        public Version Versao;
        public string Exe => Pasta == null ? null : Path.Combine(Pasta, "EchoesOfMars.exe");
        public bool Existe => Pasta != null && File.Exists(Exe);

        public static Instalacao Ler()
        {
            var r = new Instalacao();
            foreach (var vista in new[] { RegistryView.Registry64, RegistryView.Registry32 })
            {
                try
                {
                    using (var baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, vista))
                    using (var k = baseKey.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\" + Config.AppId))
                    {
                        if (k == null) continue;
                        r.Pasta = (k.GetValue("InstallLocation") as string)?.TrimEnd('\\');
                        Version.TryParse(k.GetValue("DisplayVersion") as string ?? "", out r.Versao);
                        if (r.Pasta != null) return r;
                    }
                }
                catch { }
            }
            return r;
        }
    }

    // ---------- controle (XInput) ----------
    static class Controle
    {
        [StructLayout(LayoutKind.Sequential)]
        struct Estado { public uint Pacote; public ushort Botoes; public byte LT, RT; public short LX, LY, RX, RY; }
        [DllImport("xinput1_4.dll", EntryPoint = "XInputGetState")] static extern int Get14(int i, out Estado e);
        [DllImport("xinput9_1_0.dll", EntryPoint = "XInputGetState")] static extern int Get91(int i, out Estado e);
        static bool _usar91, _semXInput;
        public const ushort A = 0x1000, B = 0x2000;

        public static ushort Botoes()
        {
            if (_semXInput) return 0;
            ushort todos = 0;
            for (int i = 0; i < 4; i++)
            {
                try
                {
                    Estado e;
                    int r = _usar91 ? Get91(i, out e) : Get14(i, out e);
                    if (r == 0) todos |= e.Botoes;
                }
                catch (DllNotFoundException) { if (_usar91) { _semXInput = true; return 0; } _usar91 = true; }
                catch { _semXInput = true; return 0; }
            }
            return todos;
        }
    }

    // ---------- janela ----------
    class Janela : Form
    {
        static readonly Color Fundo = Color.FromArgb(14, 10, 9);
        static readonly Color Laranja = Color.FromArgb(255, 122, 40);
        static readonly Color Texto = Color.FromArgb(240, 228, 216);
        static readonly Color Apagado = Color.FromArgb(150, 135, 122);

        readonly Label _estado = new Label();
        readonly Label _detalhe = new Label();
        readonly ProgressBar _barra = new ProgressBar();
        readonly Button _principal = new Button();
        readonly Button _sair = new Button();
        readonly LinkLabel _link = new LinkLabel();
        readonly Timer _timerControle = new Timer { Interval = 50 };
        ushort _botoesAntes;

        Instalacao _inst;
        Manifesto _manif;
        Release _release;      // o release mais novo com versao.json
        Release[] _releases;   // todos: um release só de patch usa o instalador completo de um release anterior
        enum Acao { Nenhuma, Jogar, Atualizar, Instalar, Tentar }
        Acao _acao;
        bool _ocupado;

        readonly string _arquivoTeste;

        public Janela(string arquivoTeste = null)
        {
            _arquivoTeste = arquivoTeste;
            if (_arquivoTeste != null) { Opacity = 0; ShowInTaskbar = false; }
            Text = "Echoes of Mars";
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = Fundo;
            ClientSize = new Size(620, 340);
            AutoScaleMode = AutoScaleMode.Dpi;
            KeyPreview = true;

            var titulo = new Label { Text = "ECHOES OF MARS", ForeColor = Laranja, Font = new Font("Segoe UI", 28f, FontStyle.Bold), AutoSize = true, Location = new Point(34, 28), BackColor = Color.Transparent };
            var sub = new Label { Text = "TECHNICAL PREVIEW · RAVELOCK STUDIOS", ForeColor = Apagado, Font = new Font("Segoe UI", 9.5f, FontStyle.Bold), AutoSize = true, Location = new Point(38, 82) };
            _estado.SetBounds(36, 128, 550, 30); _estado.ForeColor = Texto; _estado.Font = new Font("Segoe UI", 13f, FontStyle.Bold);
            _detalhe.SetBounds(36, 160, 550, 46); _detalhe.ForeColor = Apagado; _detalhe.Font = new Font("Segoe UI", 9.5f);
            _barra.SetBounds(36, 212, 548, 10); _barra.Visible = false;
            _principal.SetBounds(36, 248, 240, 52); _principal.Font = new Font("Segoe UI", 12f, FontStyle.Bold);
            Estilo(_principal, true);
            _sair.SetBounds(290, 248, 120, 52); _sair.Font = new Font("Segoe UI", 10f, FontStyle.Bold); _sair.Text = "SAIR";
            Estilo(_sair, false);
            _link.SetBounds(426, 266, 170, 20); _link.Text = "versões e notas"; _link.LinkColor = Apagado; _link.ActiveLinkColor = Laranja; _link.Font = new Font("Segoe UI", 9f);
            var rodape = new Label { Text = "controle: A confirma · B sai", ForeColor = Color.FromArgb(95, 85, 78), Font = new Font("Segoe UI", 8f), AutoSize = true, Location = new Point(38, 312) };
            var versaoL = new Label { Text = "launcher " + Config.VersaoLauncher.ToString(3), ForeColor = Color.FromArgb(95, 85, 78), Font = new Font("Segoe UI", 8f), AutoSize = true, Location = new Point(508, 312) };
            Controls.AddRange(new Control[] { titulo, sub, _estado, _detalhe, _barra, _principal, _sair, _link, rodape, versaoL });

            _principal.Click += async (s, e) => await Principal();
            _sair.Click += (s, e) => Close();
            _link.LinkClicked += (s, e) => Abrir(Config.PaginaReleases);
            AcceptButton = _principal;
            CancelButton = _sair;
            _timerControle.Tick += (s, e) => LerControle();
            Shown += async (s, e) =>
            {
                if (_arquivoTeste == null) _timerControle.Start();
                await Verificar();
                if (_arquivoTeste != null)
                {
                    var n = Environment.NewLine;
                    File.WriteAllText(_arquivoTeste, "acao=" + _acao + n + "estado=" + _estado.Text + n + "detalhe=" + _detalhe.Text + n + "botao=" + _principal.Text + n +
                        "instalado=" + (_inst?.Versao?.ToString() ?? "-") + " em " + (_inst?.Pasta ?? "-") + n + "launcher=" + Config.VersaoLauncher + n + "link=" + _link.Text + n, Encoding.UTF8);
                    Close();
                }
            };
            FormClosing += (s, e) => { if (_ocupado && MessageBox.Show(this, "A atualização ainda está em andamento. Sair mesmo assim?", "Echoes of Mars", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) e.Cancel = true; };
        }

        static void Estilo(Button b, bool primario)
        {
            b.FlatStyle = FlatStyle.Flat;
            b.FlatAppearance.BorderColor = primario ? Laranja : Color.FromArgb(90, 80, 72);
            b.FlatAppearance.BorderSize = 2;
            b.BackColor = primario ? Color.FromArgb(60, 28, 12) : Color.FromArgb(28, 22, 20);
            b.ForeColor = primario ? Color.White : Texto;
            b.Cursor = Cursors.Hand;
        }

        void LerControle()
        {
            var agora = Controle.Botoes();
            var novos = (ushort)(agora & ~_botoesAntes);
            _botoesAntes = agora;
            if (!ContainsFocus) return; // só a janela da frente responde ao controle
            if ((novos & Controle.A) != 0 && _principal.Enabled) _principal.PerformClick();
            else if ((novos & Controle.B) != 0) Close();
        }

        void Mostrar(string estado, string detalhe, Acao acao, string botao)
        {
            _estado.Text = estado;
            _detalhe.Text = detalhe ?? "";
            _acao = acao;
            _principal.Text = botao ?? "";
            _principal.Enabled = acao != Acao.Nenhuma;
            _principal.Visible = acao != Acao.Nenhuma;
            if (_principal.Visible) _principal.Focus();
        }

        static string Mb(long bytes) => bytes >= 1L << 30 ? (bytes / (double)(1L << 30)).ToString("0.0") + " GB" : (bytes / (double)(1L << 20)).ToString("0") + " MB";

        Asset AssetDe(string nome) => (_releases ?? new Release[0]).Where(r => r.Assets != null).SelectMany(r => r.Assets)
            .FirstOrDefault(a => string.Equals(a.Nome, nome, StringComparison.OrdinalIgnoreCase)); // o GitHub lista do mais novo para o mais antigo

        async Task Verificar()
        {
            _inst = Instalacao.Ler();
            Mostrar("Procurando atualizações...", _inst.Existe ? "Instalado: " + (_inst.Versao?.ToString() ?? "?") : "O jogo ainda não está instalado neste computador.", Acao.Nenhuma, null);
            _manif = null; _release = null; _releases = null;
            try
            {
                using (var wc = NovoCliente())
                {
                    var json = await wc.DownloadStringTaskAsync("https://api.github.com/repos/" + Config.Repositorio + "/releases?per_page=50");
                    _releases = Json.Ler<Release[]>(json).Where(r => !r.Rascunho && !r.Previa).ToArray();
                }
                _release = _releases.FirstOrDefault(r => r.Assets != null && r.Assets.Any(a => a.Nome == "versao.json"));
                if (_release == null) throw new Exception("nenhuma versão publicada ainda");
                var m = _release.Assets.First(a => a.Nome == "versao.json");
                using (var wc = NovoCliente()) _manif = Json.Ler<Manifesto>(await wc.DownloadStringTaskAsync(m.Url));
            }
            catch (Exception ex)
            {
                if (_inst.Existe) Mostrar("Não deu para procurar atualizações", "Dá para jogar a versão instalada (" + _inst.Versao + ").\n" + Curto(ex), Acao.Jogar, "JOGAR");
                else Mostrar("Não deu para procurar atualizações", "Confira a internet e tente de novo. " + Curto(ex), Acao.Tentar, "TENTAR DE NOVO");
                return;
            }

            Version.TryParse(_manif.Versao ?? "", out var ultima);
            if (Version.TryParse(_manif.Launcher ?? "", out var vl) && vl > Config.VersaoLauncher)
            {
                _link.Text = "launcher novo disponível";
                _link.LinkColor = Laranja;
            }
            if (_inst.Existe && ultima != null && _inst.Versao != null && _inst.Versao >= ultima)
            {
                Mostrar("Tudo em dia", "Versão " + _inst.Versao + ". " + (_manif.Notas ?? ""), Acao.Jogar, "JOGAR");
                return;
            }
            var patch = string.IsNullOrEmpty(_manif.Patch) ? null : AssetDe(_manif.Patch);
            bool patchServe = patch != null && _inst.Existe && _inst.Versao != null && (_manif.PatchDe ?? new string[0]).Contains(_inst.Versao.ToString());
            if (patchServe)
            {
                Mostrar("Atualização " + _manif.Versao + " disponível", "Instalado: " + _inst.Versao + " · download " + Mb(patch.Tamanho) + ". " + (_manif.Notas ?? ""), Acao.Atualizar, "ATUALIZAR");
                return;
            }
            long total = (_manif.Completo ?? new string[0]).Select(AssetDe).Where(a => a != null).Sum(a => a.Tamanho);
            if (total <= 0)
            {
                Mostrar("Versão " + _manif.Versao + " publicada sem instalador", "Avise o criador do jogo.", _inst.Existe ? Acao.Jogar : Acao.Tentar, _inst.Existe ? "JOGAR" : "TENTAR DE NOVO");
                return;
            }
            Mostrar(_inst.Existe ? "Versão " + _manif.Versao + " disponível" : "Instalar Echoes of Mars " + _manif.Versao,
                (_inst.Existe ? "Instalado: " + _inst.Versao + " · " : "") + "download completo de " + Mb(total) + " (o progresso salvo não é apagado). " + (_manif.Notas ?? ""),
                _inst.Existe ? Acao.Atualizar : Acao.Instalar, _inst.Existe ? "ATUALIZAR" : "INSTALAR");
        }

        static string Curto(Exception ex) => ex is WebException w && w.Response is HttpWebResponse r ? "(" + (int)r.StatusCode + " " + r.StatusDescription + ")" : "(" + ex.Message + ")";

        static WebClient NovoCliente()
        {
            var wc = new WebClient();
            wc.Headers[HttpRequestHeader.UserAgent] = Config.Agente;
            wc.Encoding = Encoding.UTF8;
            return wc;
        }

        async Task Principal()
        {
            if (_ocupado) return;
            switch (_acao)
            {
                case Acao.Jogar: Jogar(); break;
                case Acao.Tentar: await Verificar(); break;
                case Acao.Atualizar:
                case Acao.Instalar: await Atualizar(); break;
            }
        }

        void Jogar()
        {
            _inst = Instalacao.Ler();
            if (!_inst.Existe) { Mostrar("Jogo não encontrado", "Instale pelo launcher.", Acao.Tentar, "VERIFICAR"); return; }
            Process.Start(new ProcessStartInfo(_inst.Exe) { WorkingDirectory = _inst.Pasta, UseShellExecute = true });
            Close();
        }

        async Task Atualizar()
        {
            if (Process.GetProcessesByName("Marte").Any() || Process.GetProcessesByName("EchoesOfMars").Any())
            {
                Mostrar("Feche o jogo antes de atualizar", "O Echoes of Mars está aberto.", Acao.Atualizar, "TENTAR DE NOVO");
                return;
            }
            var patch = string.IsNullOrEmpty(_manif.Patch) ? null : AssetDe(_manif.Patch);
            bool usarPatch = patch != null && _inst.Existe && _inst.Versao != null && (_manif.PatchDe ?? new string[0]).Contains(_inst.Versao.ToString());
            var arquivos = usarPatch ? new[] { patch } : (_manif.Completo ?? new string[0]).Select(AssetDe).Where(a => a != null).ToArray();
            string pasta = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "EchoesOfMars", "Atualizacoes", _manif.Versao);
            long total = arquivos.Sum(a => a.Tamanho);
            try
            {
                Directory.CreateDirectory(pasta);
                var livre = new DriveInfo(Path.GetPathRoot(pasta)).AvailableFreeSpace;
                if (livre < total + (256L << 20)) { Mostrar("Sem espaço no disco", "Precisa de " + Mb(total) + " livres em " + Path.GetPathRoot(pasta) + " para o download.", Acao.Tentar, "VERIFICAR"); return; }
            }
            catch (Exception ex) { Mostrar("Não deu para criar a pasta de download", Curto(ex), Acao.Tentar, "VERIFICAR"); return; }

            _ocupado = true;
            _principal.Enabled = false;
            _sair.Enabled = false;
            _barra.Visible = true;
            _barra.Style = ProgressBarStyle.Continuous;
            _barra.Maximum = 1000;
            try
            {
                long feito = 0;
                foreach (var a in arquivos)
                {
                    string destino = Path.Combine(pasta, a.Nome);
                    if (File.Exists(destino) && new FileInfo(destino).Length == a.Tamanho) { feito += a.Tamanho; continue; } // já baixado antes
                    string parcial = destino + ".baixando";
                    using (var wc = NovoCliente())
                    {
                        long base0 = feito;
                        wc.DownloadProgressChanged += (s, e) =>
                        {
                            long agora = base0 + e.BytesReceived;
                            _barra.Value = (int)Math.Min(1000, agora * 1000 / Math.Max(1, total));
                            _estado.Text = "Baixando " + _manif.Versao + "...";
                            _detalhe.Text = Mb(agora) + " de " + Mb(total) + " · " + a.Nome;
                        };
                        await wc.DownloadFileTaskAsync(new Uri(a.Url), parcial);
                    }
                    if (new FileInfo(parcial).Length != a.Tamanho) throw new Exception("download incompleto de " + a.Nome);
                    if (File.Exists(destino)) File.Delete(destino);
                    File.Move(parcial, destino);
                    feito += a.Tamanho;
                }

                _barra.Style = ProgressBarStyle.Marquee;
                _estado.Text = usarPatch ? "Aplicando a atualização..." : "Instalando...";
                _detalhe.Text = "O Windows vai pedir permissão. " + (usarPatch ? "Leva menos de um minuto." : "Pode levar alguns minutos.");
                var ps = new ProcessStartInfo(Path.Combine(pasta, arquivos[0].Nome), "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /SP- /CLOSEAPPLICATIONS")
                { UseShellExecute = true, Verb = "runas", WorkingDirectory = pasta };
                int codigo;
                using (var p = Process.Start(ps))
                {
                    await Task.Run(() => p.WaitForExit());
                    codigo = p.ExitCode;
                }
                _inst = Instalacao.Ler();
                Version.TryParse(usarPatch || string.IsNullOrEmpty(_manif.CompletoVersao) ? _manif.Versao : _manif.CompletoVersao, out var alvo);
                if (codigo != 0 || _inst.Versao == null || (alvo != null && _inst.Versao < alvo))
                    throw new Exception("o instalador terminou com o código " + codigo + (_inst.Versao != null ? " (instalado: " + _inst.Versao + ")" : ""));
                try { Directory.Delete(pasta, true); } catch { }
                _ocupado = false;
                _barra.Visible = false;
                _sair.Enabled = true;
                Version.TryParse(_manif.Versao ?? "", out var ultima);
                if (ultima != null && _inst.Versao < ultima) { await Verificar(); if (_acao == Acao.Atualizar) await Atualizar(); return; } // completo antigo + patch: segue direto
                Mostrar("Atualizado para " + _inst.Versao, _manif.Notas ?? "", Acao.Jogar, "JOGAR");
            }
            catch (System.ComponentModel.Win32Exception) // permissão negada no UAC
            {
                _ocupado = false; _barra.Visible = false; _sair.Enabled = true;
                Mostrar("A instalação precisa da permissão do Windows", "Os arquivos já baixados ficam guardados; é só tentar de novo.", Acao.Atualizar, "TENTAR DE NOVO");
            }
            catch (Exception ex)
            {
                _ocupado = false; _barra.Visible = false; _sair.Enabled = true;
                Mostrar("A atualização não terminou", Curto(ex) + " Os arquivos baixados ficam guardados.", _inst.Existe ? Acao.Atualizar : Acao.Instalar, "TENTAR DE NOVO");
            }
        }

        static void Abrir(string url) { try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); } catch { } }

        protected override bool ProcessDialogKey(Keys k)
        {
            if (k == Keys.Escape && !_ocupado) { Close(); return true; }
            return base.ProcessDialogKey(k);
        }
    }
}
