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
using System.Reflection;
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
            // 13/12: o launcher 1.0.2 roda o "patch" com os argumentos do Inno Setup; aqui o patch é este launcher, que se
            // instala no lugar do antigo, fecha o antigo e abre a si mesmo
            if (args.Any(a => string.Equals(a, "/VERYSILENT", StringComparison.OrdinalIgnoreCase))) { Janela.InstalarComoPatch(); return; }
            int t = Array.IndexOf(args, "--trocar");
            if (t > 0 && t + 2 < args.Length) { Janela.TrocarLauncherProtegido(args[t + 1], args[t + 2]); return; }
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
        // 13/12: o "patch" deste release é só o launcher novo (ponte para o 1.0.2, que não se atualiza sozinho); do 1.0.4
        // em diante ele é ignorado como patch do jogo
        [DataMember(Name = "so_launcher")] public bool SoLauncher;
        // 13/12 (1.0.5): com a ponte no "patch", o patch do jogo vem aqui (o 1.0.2 não lê estes campos)
        [DataMember(Name = "patch_jogo")] public string PatchJogo;
        [DataMember(Name = "patch_jogo_de")] public string[] PatchJogoDe;
        public string PatchDoJogo => SoLauncher ? PatchJogo : Patch;
        public string[] PatchDoJogoDe => (SoLauncher ? PatchJogoDe : PatchDe) ?? new string[0];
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
        public bool PorMaquina; // instalada com administrador (C:\Games, antes de 08/12); a nova é só do usuário
        public string Exe => Pasta == null ? null : Path.Combine(Pasta, "EchoesOfMars.exe");
        public bool Existe => Pasta != null && File.Exists(Exe);

        public static Instalacao Ler()
        {
            var r = new Instalacao();
            // 08/12: primeiro a instalação do usuário (sem administrador), depois a antiga para o computador inteiro
            foreach (var (colmeia, vista) in new[] { (RegistryHive.CurrentUser, RegistryView.Default), (RegistryHive.LocalMachine, RegistryView.Registry64), (RegistryHive.LocalMachine, RegistryView.Registry32) })
            {
                try
                {
                    using (var baseKey = RegistryKey.OpenBaseKey(colmeia, vista))
                    using (var k = baseKey.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\" + Config.AppId))
                    {
                        if (k == null) continue;
                        r.Pasta = (k.GetValue("InstallLocation") as string)?.TrimEnd('\\');
                        Version.TryParse(k.GetValue("DisplayVersion") as string ?? "", out r.Versao);
                        r.PorMaquina = colmeia == RegistryHive.LocalMachine;
                        if (r.Pasta != null && File.Exists(Path.Combine(r.Pasta, "EchoesOfMars.exe"))) return r;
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
        public const ushort A = 0x1000, B = 0x2000, Y = 0x8000;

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

    // ---------- visual (08/12, usuário: "poderia fazer bem mais legal, com musiquinha... imagem") ----------
    // A capa do menu do jogo ao fundo, as fontes do jogo (Orbitron e Rajdhani, OFL), a música do título com mudo, botões
    // desenhados no estilo do menu. Tudo embutido no .exe (Recursos/).
    static class Recursos
    {
        public static Stream Abrir(string nome) => typeof(Recursos).Assembly.GetManifestResourceStream("EOM." + nome);
        static readonly System.Drawing.Text.PrivateFontCollection _fontes = new System.Drawing.Text.PrivateFontCollection();
        public static FontFamily Orbitron, OrbitronForte, Rajdhani, RajdhaniSemi;
        static Recursos()
        {
            foreach (var n in new[] { "Orbitron.ttf", "Rajdhani-Bold.ttf", "Rajdhani-SemiBold.ttf" })
            {
                try
                {
                    using (var s = Abrir(n))
                    {
                        var bytes = new byte[s.Length];
                        s.Read(bytes, 0, bytes.Length);
                        var p = Marshal.AllocCoTaskMem(bytes.Length); // fica alocado: a coleção usa a memória enquanto o programa roda
                        Marshal.Copy(bytes, 0, p, bytes.Length);
                        _fontes.AddMemoryFont(p, bytes.Length);
                    }
                }
                catch { }
            }
            // pelo nome exato: o Orbitron é variável e traz "Orbitron SemiBold", "Orbitron Black"...
            FontFamily Achar(string nome, string reserva) => _fontes.Families.FirstOrDefault(f => string.Equals(f.Name, nome, StringComparison.OrdinalIgnoreCase)) ?? new FontFamily(reserva);
            Orbitron = Achar("Orbitron Medium", "Segoe UI");
            OrbitronForte = Achar("Orbitron ExtraBold", "Segoe UI");
            Rajdhani = Achar("Rajdhani", "Segoe UI");
            RajdhaniSemi = Achar("Rajdhani SemiBold", "Segoe UI");
        }
        public static string Familias() => string.Join(", ", _fontes.Families.Select(f => f.Name)) + " | semi=" + RajdhaniSemi?.Name + " raj=" + Rajdhani?.Name;
        public static Image Capa()
        {
            try { using (var s = Abrir("capa.jpg")) return new Bitmap(Image.FromStream(s)); } catch { return null; }
        }
    }

    static class Musica
    {
        [DllImport("winmm.dll", CharSet = CharSet.Unicode)] static extern int mciSendString(string comando, StringBuilder ret, int tam, IntPtr janela);
        static bool _aberta;
        public static int Volume; // 0..1000
        public static void Tocar()
        {
            try
            {
                string pasta = Path.Combine(Path.GetTempPath(), "EchoesOfMarsLauncher");
                Directory.CreateDirectory(pasta);
                string arq = Path.Combine(pasta, "musica.mp3");
                using (var s = Recursos.Abrir("musica.mp3"))
                {
                    if (!File.Exists(arq) || new FileInfo(arq).Length != s.Length)
                        using (var f = File.Create(arq)) s.CopyTo(f);
                }
                mciSendString("close eom", null, 0, IntPtr.Zero);
                if (mciSendString("open \"" + arq + "\" type mpegvideo alias eom", null, 0, IntPtr.Zero) != 0) return;
                _aberta = true;
                Ajustar(0);
                mciSendString("play eom repeat", null, 0, IntPtr.Zero);
            }
            catch { }
        }
        public static void Ajustar(int v)
        {
            Volume = Math.Max(0, Math.Min(1000, v));
            if (Volume > 0)
            {
                // 13/12: religar a música não tocava nada; garante o aparelho aberto e tocando antes de subir o volume
                if (!_aberta) { Tocar(); Volume = Math.Max(0, Math.Min(1000, v)); }
                var modo = new StringBuilder(32);
                if (_aberta && mciSendString("status eom mode", modo, modo.Capacity, IntPtr.Zero) == 0 && modo.ToString() != "playing")
                    mciSendString("play eom repeat", null, 0, IntPtr.Zero);
            }
            if (_aberta) mciSendString("setaudio eom volume to " + Volume, null, 0, IntPtr.Zero);
        }
        public static void Parar() { if (_aberta) { mciSendString("close eom", null, 0, IntPtr.Zero); _aberta = false; } }
    }

    static class Preferencia
    {
        const string Chave = @"Software\Ravelock\EchoesOfMarsLauncher";
        public static bool Mudo
        {
            get { try { using (var k = Registry.CurrentUser.OpenSubKey(Chave)) return (k?.GetValue("Mudo") as int? ?? 0) == 1; } catch { return false; } }
            set { try { using (var k = Registry.CurrentUser.CreateSubKey(Chave)) k.SetValue("Mudo", value ? 1 : 0, RegistryValueKind.DWord); } catch { } }
        }
    }

    /// <summary>Texto desenhado por cima da capa (fonte do jogo, sombra).</summary>
    class Rotulo : Control
    {
        public Font Fonte; public Color Cor = Color.White; public bool Link; public StringAlignment Alinhar = StringAlignment.Near;
        bool _sobre;
        public Color LinkColor { get => Cor; set { Cor = value; Invalidate(); } }
        public Rotulo()
        {
            SetStyle(ControlStyles.SupportsTransparentBackColor | ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            BackColor = Color.Transparent;
            TabStop = false;
        }
        protected override void OnTextChanged(EventArgs e) { base.OnTextChanged(e); Invalidate(); }
        protected override void OnMouseEnter(EventArgs e) { _sobre = true; if (Link) { Cursor = Cursors.Hand; Invalidate(); } base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { _sobre = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
            var f = Fonte ?? Font;
            using (var fmt = new StringFormat(Height < 30 ? StringFormatFlags.NoWrap : 0) { Alignment = Alinhar, Trimming = StringTrimming.EllipsisWord })
            using (var sombra = new SolidBrush(Color.FromArgb(170, 0, 0, 0)))
            using (var b = new SolidBrush(Link && _sobre ? Color.FromArgb(255, 160, 90) : Cor))
            using (var fu = Link && _sobre ? new Font(f, f.Style | FontStyle.Underline) : null)
            {
                var r = new RectangleF(0, 0, Width, Height);
                var r2 = r; r2.Offset(1.5f, 1.5f);
                g.DrawString(Text, fu ?? f, sombra, r2, fmt);
                g.DrawString(Text, fu ?? f, b, r, fmt);
            }
        }
    }

    /// <summary>Barra de progresso laranja (contínua ou "andando").</summary>
    class Barra : Control
    {
        int _valor; public int Maximum = 1000; ProgressBarStyle _estilo = ProgressBarStyle.Continuous;
        readonly Timer _anim = new Timer { Interval = 30 }; float _fase;
        public int Value { get => _valor; set { _valor = Math.Max(0, Math.Min(Maximum, value)); Invalidate(); } }
        public ProgressBarStyle Style { get => _estilo; set { _estilo = value; _anim.Enabled = value == ProgressBarStyle.Marquee; Invalidate(); } }
        public Barra()
        {
            SetStyle(ControlStyles.SupportsTransparentBackColor | ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint, true);
            BackColor = Color.Transparent;
            _anim.Tick += (s, e) => { _fase = (_fase + 0.012f) % 1.3f; Invalidate(); };
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            using (var fundo = new SolidBrush(Color.FromArgb(150, 40, 26, 20))) g.FillRectangle(fundo, ClientRectangle);
            RectangleF cheio = _estilo == ProgressBarStyle.Marquee
                ? new RectangleF((_fase - 0.3f) * Width, 0, Width * 0.3f, Height)
                : new RectangleF(0, 0, Width * (_valor / (float)Math.Max(1, Maximum)), Height);
            if (cheio.Width <= 0) return;
            using (var b = new System.Drawing.Drawing2D.LinearGradientBrush(new RectangleF(0, 0, Width, Height), Color.FromArgb(255, 90, 20), Color.FromArgb(255, 170, 70), 0f))
                g.FillRectangle(b, cheio);
        }
    }

    /// <summary>Botão no estilo do menu do jogo: moldura laranja, acende com o mouse ou o foco.</summary>
    class Botao : Control
    {
        public Font Fonte; public bool Primario = true; public bool Icone;
        bool _sobre, _apertado;
        public Botao()
        {
            SetStyle(ControlStyles.SupportsTransparentBackColor | ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.Selectable, true);
            BackColor = Color.Transparent;
            Cursor = Cursors.Hand;
        }
        public void PerformClick() { if (Enabled && Visible) OnClick(EventArgs.Empty); }
        protected override void OnTextChanged(EventArgs e) { base.OnTextChanged(e); Invalidate(); }
        protected override void OnEnabledChanged(EventArgs e) { base.OnEnabledChanged(e); Invalidate(); }
        protected override void OnMouseEnter(EventArgs e) { _sobre = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { _sobre = false; _apertado = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e) { _apertado = true; Invalidate(); base.OnMouseDown(e); }
        protected override void OnMouseUp(MouseEventArgs e) { _apertado = false; Invalidate(); base.OnMouseUp(e); }
        protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
        protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
            var r = new Rectangle(1, 1, Width - 3, Height - 3);
            bool aceso = Enabled && (_sobre || (Primario && Focused));
            if (!Icone)
            {
                Color c1 = !Enabled ? Color.FromArgb(150, 40, 34, 30) : aceso ? Color.FromArgb(235, 255, 110, 30) : Color.FromArgb(200, 120, 44, 12);
                Color c2 = !Enabled ? Color.FromArgb(150, 30, 26, 24) : aceso ? Color.FromArgb(235, 200, 70, 15) : Color.FromArgb(200, 70, 24, 8);
                if (_apertado) { var t = c1; c1 = c2; c2 = t; }
                using (var b = new System.Drawing.Drawing2D.LinearGradientBrush(r, c1, c2, 90f)) g.FillRectangle(b, r);
                using (var p = new Pen(Enabled ? Color.FromArgb(255, 255, 160, 90) : Color.FromArgb(120, 120, 110, 100), aceso ? 2.5f : 1.5f)) g.DrawRectangle(p, r);
                // cantos cortados do HUD do jogo
                using (var p = new Pen(Color.FromArgb(Enabled ? 255 : 120, 255, 210, 160), 3f))
                {
                    g.DrawLine(p, r.Left, r.Top + 10, r.Left, r.Top); g.DrawLine(p, r.Left, r.Top, r.Left + 10, r.Top);
                    g.DrawLine(p, r.Right, r.Bottom - 10, r.Right, r.Bottom); g.DrawLine(p, r.Right, r.Bottom, r.Right - 10, r.Bottom);
                }
            }
            else if (_sobre)
            {
                using (var b = new SolidBrush(Color.FromArgb(90, 255, 255, 255))) g.FillRectangle(b, r);
            }
            using (var fmt = new StringFormat(StringFormatFlags.NoWrap) { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
            using (var sombra = new SolidBrush(Color.FromArgb(160, 0, 0, 0)))
            using (var b = new SolidBrush(Enabled ? Color.White : Color.FromArgb(150, 160, 150, 140)))
            {
                var rt = new RectangleF(0, 0, Width, Height);
                // palavra comprida (ATUALIZAR, INSTALAR): a letra diminui até caber numa linha só
                var f = Fonte ?? Font;
                Font menor = null;
                float tam = f.Size;
                while (!Icone && tam > 8f && g.MeasureString(Text ?? "", menor ?? f).Width > Width - 24)
                {
                    tam -= 0.5f; menor?.Dispose(); menor = new Font(f.FontFamily, tam, f.Style, f.Unit);
                }
                if (!Icone) { var rs = rt; rs.Offset(1.5f, 1.5f); g.DrawString(Text, menor ?? f, sombra, rs, fmt); }
                g.DrawString(Text, menor ?? f, b, rt, fmt);
                menor?.Dispose();
            }
        }
        protected override bool IsInputKey(Keys k) => k == Keys.Enter || base.IsInputKey(k);
        protected override void OnKeyDown(KeyEventArgs e) { if (e.KeyCode == Keys.Enter || e.KeyCode == Keys.Space) { PerformClick(); e.Handled = true; } base.OnKeyDown(e); }
    }

    // ---------- janela ----------
    class Janela : Form
    {
        readonly Rotulo _estado = new Rotulo();
        readonly Rotulo _detalhe = new Rotulo();
        readonly Barra _barra = new Barra();
        readonly Botao _principal = new Botao();
        readonly Botao _sair = new Botao { Icone = true, Primario = false };
        readonly Botao _minimizar = new Botao { Icone = true, Primario = false };
        readonly Botao _som = new Botao { Icone = true, Primario = false };
        readonly Rotulo _somTexto = new Rotulo { Link = true };   // 08/12 (usuário: "tem que ter a opção de deixar mudo")
        readonly Rotulo _link = new Rotulo { Link = true };
        readonly Rotulo _selo = new Rotulo { Text = "TECHNICAL PREVIEW" };
        readonly Timer _timerCamera = new Timer { Interval = 50 };
        Bitmap _quadro;           // capa + sombras do quadro atual (as letras e os botões desenham por cima dele)
        readonly Stopwatch _relogio = Stopwatch.StartNew();
        readonly Timer _timerControle = new Timer { Interval = 50 };
        readonly Timer _timerVolume = new Timer { Interval = 40 };
        readonly Image _capa = Recursos.Capa();
        ushort _botoesAntes;
        int _volumeAlvo;
        bool _fechando;

        Instalacao _inst;
        Manifesto _manif;
        Release _release;      // o release mais novo com versao.json
        Release[] _releases;   // todos: um release só de patch usa o instalador completo de um release anterior
        enum Acao { Nenhuma, Jogar, Atualizar, Instalar, Tentar }
        Acao _acao;
        bool _ocupado;
        bool _musicaPedida; // 13/12: o jogador ligou a música durante o download: ela toca mesmo baixando

        readonly string _arquivoTeste;
        const int VolumeMusica = 420;

        [DllImport("user32.dll")] static extern bool ReleaseCapture();
        [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr h, int msg, int w, int l);

        public Janela(string arquivoTeste = null)
        {
            _arquivoTeste = arquivoTeste;
            if (_arquivoTeste != null) { Opacity = 0; ShowInTaskbar = false; }
            Text = "Echoes of Mars";
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = Color.FromArgb(14, 8, 6);
            AutoScaleMode = AutoScaleMode.Dpi;
            AutoScaleDimensions = new SizeF(96f, 96f);
            ClientSize = new Size(960, 540);
            DoubleBuffered = true;
            KeyPreview = true;

            var mdl2 = new FontFamily("Segoe MDL2 Assets");
            _estado.SetBounds(46, 398, 610, 30); _estado.Fonte = new Font(Recursos.Orbitron, 13f, FontStyle.Regular, GraphicsUnit.Point); _estado.Cor = Color.FromArgb(255, 238, 226);
            _detalhe.SetBounds(48, 430, 610, 58); _detalhe.Fonte = new Font(Recursos.RajdhaniSemi, 13f, FontStyle.Regular, GraphicsUnit.Point); _detalhe.Cor = Color.FromArgb(214, 196, 184);
            _barra.SetBounds(48, 492, 610, 5); _barra.Visible = false;
            _principal.SetBounds(694, 404, 218, 66); _principal.Fonte = new Font(Recursos.OrbitronForte, 16f, FontStyle.Regular, GraphicsUnit.Point); _principal.TabIndex = 0;
            var dica = new Rotulo { Text = "Enter ou A  ·  música: M ou Y", Cor = Color.FromArgb(160, 145, 135), Alinhar = StringAlignment.Center };
            dica.Fonte = new Font(Recursos.RajdhaniSemi, 10.5f, FontStyle.Regular, GraphicsUnit.Point); dica.SetBounds(640, 476, 272, 20); dica.Alinhar = StringAlignment.Far;
            _link.SetBounds(48, 508, 360, 22); _link.Fonte = new Font(Recursos.RajdhaniSemi, 11.5f, FontStyle.Regular, GraphicsUnit.Point); _link.Cor = Color.FromArgb(200, 180, 165); _link.Text = "versões e notas";
            var rodape = new Rotulo { Text = "RAVELOCK STUDIOS   ·   launcher " + Config.VersaoLauncher.ToString(3), Cor = Color.FromArgb(140, 128, 118), Alinhar = StringAlignment.Far };
            rodape.Fonte = new Font(Recursos.RajdhaniSemi, 10.5f, FontStyle.Regular, GraphicsUnit.Point); rodape.SetBounds(560, 506, 352, 20);
            _selo.SetBounds(18, 8, 400, 22); _selo.Fonte = new Font(Recursos.Orbitron, 9f, FontStyle.Regular, GraphicsUnit.Point); _selo.Cor = Color.FromArgb(255, 170, 110);
            _sair.SetBounds(912, 0, 48, 34); _sair.Text = "\uE8BB"; _sair.Fonte = new Font(mdl2, 10f); _sair.TabStop = false;
            _minimizar.SetBounds(864, 0, 48, 34); _minimizar.Text = "\uE921"; _minimizar.Fonte = new Font(mdl2, 10f); _minimizar.TabStop = false;
            _som.SetBounds(816, 0, 48, 34); _som.Fonte = new Font(mdl2, 11f); _som.TabStop = false;
            _somTexto.SetBounds(476, 8, 338, 22); _somTexto.Fonte = new Font(Recursos.RajdhaniSemi, 11.5f, FontStyle.Regular, GraphicsUnit.Point);
            _somTexto.Alinhar = StringAlignment.Far; _somTexto.Cor = Color.FromArgb(225, 210, 198);
            Controls.AddRange(new Control[] { _estado, _detalhe, _barra, _principal, dica, _link, rodape, _selo, _sair, _minimizar, _som, _somTexto });

            _principal.Click += async (s, e) => await Principal();
            _sair.Click += (s, e) => Close();
            _minimizar.Click += (s, e) => WindowState = FormWindowState.Minimized;
            _som.Click += (s, e) => AlternarSom();
            _somTexto.Click += (s, e) => AlternarSom();
            KeyDown += (s, e) => { if (e.KeyCode == Keys.M) { AlternarSom(); e.Handled = true; e.SuppressKeyPress = true; } }; // letras não passam pelo ProcessDialogKey
            _link.Click += (s, e) => Abrir(Config.PaginaReleases);
            AtualizarIconeSom();
            _timerControle.Tick += (s, e) => LerControle();
            _timerVolume.Tick += (s, e) =>
            {
                int v = Musica.Volume + Math.Sign(_volumeAlvo - Musica.Volume) * 12;
                if (Math.Abs(_volumeAlvo - Musica.Volume) <= 12) v = _volumeAlvo;
                Musica.Ajustar(v);
                if (v == _volumeAlvo) _timerVolume.Stop();
            };
            _timerCamera.Tick += (s, e) =>
            {
                int ax = _quadroX, ay = _quadroY;
                MontarQuadro();
                if (_quadroX != ax || _quadroY != ay) Invalidate(true);          // a capa andou um pixel: tudo
                else Invalidate(new Rectangle(44, 386, 90, 8), false);           // só o filete que pulsa
            };
            MouseDown += (s, e) => { if (e.Button == MouseButtons.Left) { ReleaseCapture(); SendMessage(Handle, 0xA1, 0x2, 0); } }; // arrastar pela imagem
            Shown += async (s, e) =>
            {
                ApagarLauncherAntigo();
                if (_arquivoTeste == null)
                {
                    _timerControle.Start();
                    _timerCamera.Start();
                    Musica.Tocar();
                    Volume(VolumeAgora());
                }
                await Verificar();
                if (Environment.GetCommandLineArgs().Contains("--continuar") && (_acao == Acao.Atualizar || _acao == Acao.Instalar)) { await Atualizar(); return; }
                if (_arquivoTeste != null)
                {
                    if (_arquivoTeste.EndsWith(".png", StringComparison.OrdinalIgnoreCase)) // foto da janela (conferir o visual)
                    {
                        using (var bmp = new Bitmap(ClientSize.Width, ClientSize.Height))
                        {
                            DrawToBitmap(bmp, new Rectangle(0, 0, ClientSize.Width, ClientSize.Height));
                            bmp.Save(_arquivoTeste, System.Drawing.Imaging.ImageFormat.Png);
                        }
                        Close();
                        return;
                    }
                    var n = Environment.NewLine;
                    File.WriteAllText(_arquivoTeste, "acao=" + _acao + n + "estado=" + _estado.Text + n + "detalhe=" + _detalhe.Text + n + "botao=" + _principal.Text + n +
                        "instalado=" + (_inst?.Versao?.ToString() ?? "-") + " em " + (_inst?.Pasta ?? "-") + n + "launcher=" + Config.VersaoLauncher + n + "link=" + _link.Text + n + "fontes=" + Recursos.Familias() + n, Encoding.UTF8);
                    Close();
                }
            };
            FormClosing += (s, e) =>
            {
                if (_ocupado && MessageBox.Show(this, "A atualização ainda está em andamento. Sair mesmo assim?", "Echoes of Mars", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) { e.Cancel = true; return; }
                Musica.Parar();
            };
        }

        void Volume(int alvo) { _volumeAlvo = alvo; _timerVolume.Start(); }

        void AlternarSom()
        {
            Preferencia.Mudo = !Preferencia.Mudo;
            _musicaPedida = !Preferencia.Mudo && _ocupado;
            Volume(VolumeAgora());
            AtualizarIconeSom();
        }
        void AtualizarIconeSom()
        {
            _som.Text = Preferencia.Mudo ? "\uE74F" : "\uE767";
            _somTexto.Text = Preferencia.Mudo ? "MÚSICA DESLIGADA  (M)" : "MÚSICA LIGADA  (M)";
        }

        /// <summary>Volume certo agora: mudo, ou baixando/instalando (a música some sozinha), ou o normal.</summary>
        int VolumeAgora() => Preferencia.Mudo || (_ocupado && !_musicaPedida) ? 0 : VolumeMusica;

        Bitmap _capaGrande, _sombras; // feitos uma vez: a capa 6 % maior (para deslizar) e as sombras por cima

        void PrepararCamadas(int w, int h)
        {
            _capaGrande?.Dispose(); _sombras?.Dispose();
            int cw = (int)(w * 1.06f), ch = (int)(h * 1.06f);
            _capaGrande = new Bitmap(cw, ch, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
            using (var g = Graphics.FromImage(_capaGrande))
            {
                g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                if (_capa != null) g.DrawImage(_capa, 0, 0, cw, ch); else using (var b = new SolidBrush(BackColor)) g.FillRectangle(b, 0, 0, cw, ch);
            }
            _sombras = new Bitmap(w, h, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
            using (var g = Graphics.FromImage(_sombras))
            {
                // faixa escura embaixo (o texto lê sobre a areia); começa 2 px antes para não marcar uma linha
                int y0 = (int)(h * 0.56f);
                using (var b = new System.Drawing.Drawing2D.LinearGradientBrush(new Rectangle(0, y0 - 2, w, h - y0 + 4), Color.FromArgb(0, 10, 5, 3), Color.FromArgb(240, 10, 5, 3), 90f))
                { b.WrapMode = System.Drawing.Drawing2D.WrapMode.TileFlipXY; g.FillRectangle(b, 0, y0 - 2, w, h - y0 + 2); }
                int hc = (int)(h * 0.1f);
                using (var b = new System.Drawing.Drawing2D.LinearGradientBrush(new Rectangle(0, -1, w, hc + 2), Color.FromArgb(150, 0, 0, 0), Color.FromArgb(0, 0, 0, 0), 90f))
                { b.WrapMode = System.Drawing.Drawing2D.WrapMode.TileFlipXY; g.FillRectangle(b, 0, 0, w, hc); }
                using (var pn = new Pen(Color.FromArgb(110, 255, 140, 60), 1f)) g.DrawRectangle(pn, 0, 0, w - 1, h - 1);
            }
        }

        /// <summary>Monta o quadro: a capa desliza bem devagar (câmera), as sombras por cima e o filete que pulsa.</summary>
        void MontarQuadro()
        {
            int w = ClientSize.Width, h = ClientSize.Height;
            if (w <= 0 || h <= 0) return;
            if (_quadro == null || _quadro.Width != w || _quadro.Height != h)
            {
                _quadro?.Dispose(); _quadro = new Bitmap(w, h, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
                PrepararCamadas(w, h);
            }
            double t = _relogio.Elapsed.TotalSeconds;
            int mx = (_capaGrande.Width - w) / 2, my = (_capaGrande.Height - h) / 2;
            int x = -mx + (int)Math.Round(Math.Sin(t * 0.045) * mx * 0.9), y = -my + (int)Math.Round(Math.Cos(t * 0.06) * my * 0.8);
            using (var g = Graphics.FromImage(_quadro))
            {
                g.CompositingMode = System.Drawing.Drawing2D.CompositingMode.SourceCopy;
                g.DrawImageUnscaled(_capaGrande, x, y);
                g.CompositingMode = System.Drawing.Drawing2D.CompositingMode.SourceOver;
                g.DrawImageUnscaled(_sombras, 0, 0);
                int pulso = 150 + (int)(80 * Math.Sin(t * 1.6));
                using (var pn = new Pen(Color.FromArgb(pulso, 255, 110, 30), 2f)) g.DrawLine(pn, 48, 390, 128, 390);
            }
            _quadroX = x; _quadroY = y;
        }
        int _quadroX = int.MinValue, _quadroY;

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            if (_quadro == null || _quadro.Width != ClientSize.Width) MontarQuadro();
            if (_quadro != null) e.Graphics.DrawImageUnscaled(_quadro, 0, 0);
        }

        void LerControle()
        {
            var agora = Controle.Botoes();
            var novos = (ushort)(agora & ~_botoesAntes);
            _botoesAntes = agora;
            if (!ContainsFocus) return; // só a janela da frente responde ao controle
            if ((novos & Controle.A) != 0 && _principal.Enabled) _principal.PerformClick();
            else if ((novos & Controle.B) != 0) Close();
            else if ((novos & Controle.Y) != 0) AlternarSom();
        }

        void Mostrar(string estado, string detalhe, Acao acao, string botao)
        {
            _selo.Text = "TECHNICAL PREVIEW" + (_inst != null && _inst.Existe && _inst.Versao != null ? "  ·  " + _inst.Versao : "");
            _estado.Text = estado;
            _detalhe.Text = detalhe ?? "";
            _acao = acao;
            _principal.Text = botao ?? "";
            _principal.Enabled = acao != Acao.Nenhuma;
            _principal.Visible = acao != Acao.Nenhuma;
            if (_principal.Visible) _principal.Focus();
        }

        static string Velocidade(double bps) => bps >= 1 << 20 ? (bps / (1 << 20)).ToString("0.0") + " MB/s" : (bps / 1024).ToString("0") + " KB/s";
        static string Tempo(double seg)
        {
            if (double.IsNaN(seg) || double.IsInfinity(seg) || seg < 0) return "...";
            var t = TimeSpan.FromSeconds(Math.Ceiling(seg));
            if (t.TotalHours >= 1) return (int)t.TotalHours + " h " + t.Minutes + " min";
            if (t.TotalMinutes >= 1) return t.Minutes + " min " + t.Seconds.ToString("00") + " s";
            return t.Seconds + " s";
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
                // 13/12: o launcher se atualiza sozinho antes de olhar o jogo; sem permissão na pasta, fica o aviso
                if (await AtualizarLauncher(vl)) return;
                _link.Text = "launcher novo disponível";
                _link.LinkColor = Color.FromArgb(255, 140, 60);
            }
            if (_inst.Existe && ultima != null && _inst.Versao != null && _inst.Versao >= ultima)
            {
                Mostrar("Pronto para jogar", "Versão " + _inst.Versao + "  ·  " + (_manif.Notas ?? ""), Acao.Jogar, "JOGAR");
                return;
            }
            var patch = string.IsNullOrEmpty(_manif.PatchDoJogo) ? null : AssetDe(_manif.PatchDoJogo);
            bool patchServe = patch != null && _inst.Existe && _inst.Versao != null && _manif.PatchDoJogoDe.Contains(_inst.Versao.ToString());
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

        /// <summary>13/12: baixa o launcher do release, troca o próprio .exe (o Windows deixa renomear o .exe em uso) e se reabre.
        /// Não roda no modo de teste, na cópia temporária (--continuar), logo depois de se atualizar (--atualizado) nem
        /// baixando o jogo. Confere o tamanho e a versão do arquivo baixado antes de trocar; qualquer falha desfaz a troca.</summary>
        async Task<bool> AtualizarLauncher(Version nova)
        {
            var args = Environment.GetCommandLineArgs();
            if (_arquivoTeste != null || _ocupado || args.Contains("--continuar") || args.Contains("--atualizado")) return false;
            var a = _release?.Assets?.FirstOrDefault(x => string.Equals(x.Nome, "EchoesOfMarsLauncher.exe", StringComparison.OrdinalIgnoreCase));
            if (a == null) return false;
            string eu = Application.ExecutablePath, novo = eu + ".novo", antigo = eu + ".antigo";
            if (!PastaGravavel(Path.GetDirectoryName(eu))) return await AtualizarLauncherComPermissao(a, nova, eu);
            try
            {
                Mostrar("Atualizando o launcher para " + nova.ToString(3) + "...", "Só um instante.", Acao.Nenhuma, null);
                if (File.Exists(novo)) File.Delete(novo);
                using (var wc = NovoCliente()) await wc.DownloadFileTaskAsync(new Uri(a.Url), novo);
                if (a.Tamanho > 0 && new FileInfo(novo).Length != a.Tamanho) throw new Exception("download incompleto");
                var vNovo = AssemblyName.GetAssemblyName(novo).Version; // também confirma que é um launcher de verdade
                if (vNovo <= Config.VersaoLauncher) throw new Exception("o arquivo publicado é o launcher " + vNovo);
                if (File.Exists(antigo)) File.Delete(antigo);
                File.Move(eu, antigo);
                try { File.Move(novo, eu); } catch { File.Move(antigo, eu); throw; }
                Musica.Parar();
                Process.Start(new ProcessStartInfo(eu, "--atualizado") { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(eu) });
                Close();
                return true;
            }
            catch
            {
                try { if (File.Exists(novo)) File.Delete(novo); } catch { }
                return false;
            }
        }

        static bool PastaGravavel(string pasta)
        {
            try { string f = Path.Combine(pasta, ".eom_escrita"); File.WriteAllText(f, ""); File.Delete(f); return true; }
            catch { return false; }
        }

        /// <summary>13/12: launcher numa pasta protegida (Arquivos de Programas etc.): baixa o novo para a pasta temporária e
        /// abre ele com a permissão do Windows (UAC) para trocar o arquivo; recusou a permissão → fica o aviso.</summary>
        async Task<bool> AtualizarLauncherComPermissao(Asset a, Version nova, string eu)
        {
            string tmp = Path.Combine(Path.GetTempPath(), "EchoesOfMarsLauncher");
            string novo = Path.Combine(tmp, "EchoesOfMarsLauncher_novo.exe");
            try
            {
                Mostrar("Atualizando o launcher para " + nova.ToString(3) + "...", "O Windows vai pedir permissão.", Acao.Nenhuma, null);
                Directory.CreateDirectory(tmp);
                if (File.Exists(novo)) File.Delete(novo);
                using (var wc = NovoCliente()) await wc.DownloadFileTaskAsync(new Uri(a.Url), novo);
                if (a.Tamanho > 0 && new FileInfo(novo).Length != a.Tamanho) throw new Exception("download incompleto");
                if (AssemblyName.GetAssemblyName(novo).Version <= Config.VersaoLauncher) throw new Exception("versão antiga publicada");
                Process.Start(new ProcessStartInfo(novo, "--trocar \"" + eu + "\" " + Process.GetCurrentProcess().Id) { UseShellExecute = true, Verb = "runas" });
                Musica.Parar();
                Close();
                return true;
            }
            catch { return false; } // permissão recusada ou download falhou: segue com o launcher atual
        }

        /// <summary>13/12: ponte para o launcher 1.0.2 (que só sabe atualizar o jogo). Ele baixa este .exe como "patch" e o roda
        /// com /VERYSILENT (com permissão do Windows se a instalação for de administrador). Aqui: fecha os launchers abertos
        /// (a cópia temporária do 1.0.2 espera este processo), copia este .exe para a pasta do jogo e abre o launcher novo
        /// pelo Explorer, sem elevação. A partir dele o resto é normal (o patch so_launcher é ignorado).</summary>
        public static void InstalarComoPatch()
        {
            var inst = Instalacao.Ler();
            if (inst.Pasta == null) return;
            string destino = Path.Combine(inst.Pasta, "EchoesOfMarsLauncher.exe");
            // fecha só o launcher que espera este processo: a cópia temporária do 1.0.2 (ou ele mesmo, na pasta do jogo)
            string copiaTemp = Path.Combine(Path.GetTempPath(), "EchoesOfMarsLauncher", "EchoesOfMarsLauncher.exe");
            foreach (var p in Process.GetProcessesByName("EchoesOfMarsLauncher"))
            {
                try
                {
                    string caminho = p.MainModule.FileName;
                    if (string.Equals(caminho, copiaTemp, StringComparison.OrdinalIgnoreCase) || string.Equals(caminho, destino, StringComparison.OrdinalIgnoreCase))
                    { p.Kill(); p.WaitForExit(5000); }
                }
                catch { }
            }
            string antigo = destino + ".antigo";
            for (int i = 0; i < 20; i++)
            {
                try
                {
                    if (File.Exists(antigo)) File.Delete(antigo);
                    if (File.Exists(destino)) File.Move(destino, antigo); // o Windows deixa renomear mesmo se ainda estiver aberto
                    File.Copy(Application.ExecutablePath, destino, true);
                    break;
                }
                catch { if (!File.Exists(destino) && File.Exists(antigo)) { try { File.Move(antigo, destino); } catch { } } System.Threading.Thread.Sleep(500); }
            }
            try { Process.Start(new ProcessStartInfo("explorer.exe", "\"" + destino + "\"") { UseShellExecute = true }); } catch { }
        }

        /// <summary>Roda na cópia nova, com permissão: espera o launcher velho fechar, copia a si mesma por cima dele e
        /// reabre o launcher pelo Explorer (sem a permissão de administrador, para o jogo não abrir elevado).</summary>
        public static void TrocarLauncherProtegido(string destino, string pid)
        {
            try { if (int.TryParse(pid, out var id)) Process.GetProcessById(id).WaitForExit(15000); } catch { }
            for (int i = 0; i < 20; i++)
            {
                try { File.Copy(Application.ExecutablePath, destino, true); break; }
                catch { System.Threading.Thread.Sleep(500); }
            }
            try { Process.Start(new ProcessStartInfo("explorer.exe", "\"" + destino + "\"") { UseShellExecute = true }); } catch { }
        }

        /// <summary>Apaga o .exe antigo que ficou da troca (o processo velho pode levar um instante para fechar).</summary>
        static void ApagarLauncherAntigo()
        {
            string antigo = Application.ExecutablePath + ".antigo";
            if (!File.Exists(antigo)) return;
            Task.Run(async () => { for (int i = 0; i < 20 && File.Exists(antigo); i++) { try { File.Delete(antigo); } catch { await Task.Delay(500); } } });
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
            Musica.Parar();
            Process.Start(new ProcessStartInfo(_inst.Exe) { WorkingDirectory = _inst.Pasta, UseShellExecute = true });
            Close();
        }

        async Task Atualizar()
        {
            // 08/12: o launcher instalado mora na pasta do jogo e o instalador troca ele também; antes de instalar ele se
            // copia para a pasta temporária e a cópia continua a atualização sozinha (--continuar)
            string eu = Application.ExecutablePath;
            if (_inst != null && _inst.Existe && eu.StartsWith(Path.GetFullPath(_inst.Pasta).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    string tmp = Path.Combine(Path.GetTempPath(), "EchoesOfMarsLauncher");
                    Directory.CreateDirectory(tmp);
                    string copia = Path.Combine(tmp, "EchoesOfMarsLauncher.exe");
                    File.Copy(eu, copia, true);
                    Musica.Parar();
                    Process.Start(new ProcessStartInfo(copia, "--continuar") { UseShellExecute = true });
                    Close();
                    return;
                }
                catch { } // sem a cópia, segue daqui mesmo
            }
            if (Process.GetProcessesByName("Marte").Any() || Process.GetProcessesByName("EchoesOfMars").Any())
            {
                Mostrar("Feche o jogo antes de atualizar", "O Echoes of Mars está aberto.", Acao.Atualizar, "TENTAR DE NOVO");
                return;
            }
            var patch = string.IsNullOrEmpty(_manif.PatchDoJogo) ? null : AssetDe(_manif.PatchDoJogo);
            bool usarPatch = patch != null && _inst.Existe && _inst.Versao != null && _manif.PatchDoJogoDe.Contains(_inst.Versao.ToString());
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
            Volume(VolumeAgora()); // baixando 5 GB: a música some devagar e só volta no fim
            _principal.Enabled = false;
            _sair.Enabled = false;
            _barra.Visible = true;
            _barra.Style = ProgressBarStyle.Continuous;
            _barra.Maximum = 1000;
            try
            {
                long feito = 0;
                // 13/12: velocidade e tempo restante (média suavizada, só dos bytes baixados nesta sessão)
                var relogio = Stopwatch.StartNew();
                long sessaoBase = 0, ultimosBytes = 0;
                double ultimoT = 0, velocidade = 0;
                foreach (var a in arquivos)
                {
                    string destino = Path.Combine(pasta, a.Nome);
                    if (File.Exists(destino) && new FileInfo(destino).Length == a.Tamanho) { feito += a.Tamanho; continue; } // já baixado antes
                    string parcial = destino + ".baixando";
                    using (var wc = NovoCliente())
                    {
                        long base0 = feito, sessao0 = sessaoBase;
                        wc.DownloadProgressChanged += (s, e) =>
                        {
                            long agora = base0 + e.BytesReceived;
                            long sessao = sessao0 + e.BytesReceived;
                            double t = relogio.Elapsed.TotalSeconds;
                            if (t - ultimoT >= 1.0)
                            {
                                double inst = (sessao - ultimosBytes) / (t - ultimoT);
                                velocidade = velocidade <= 0 ? inst : velocidade * 0.85 + inst * 0.15;
                                ultimoT = t; ultimosBytes = sessao;
                            }
                            _barra.Value = (int)Math.Min(1000, agora * 1000 / Math.Max(1, total));
                            _estado.Text = "Baixando " + _manif.Versao + "...";
                            _detalhe.Text = Mb(agora) + " de " + Mb(total) + " · " + (velocidade > 0
                                ? Velocidade(velocidade) + " · faltam " + Tempo((total - agora) / velocidade)
                                : "calculando o tempo...");
                        };
                        await wc.DownloadFileTaskAsync(new Uri(a.Url), parcial);
                    }
                    if (new FileInfo(parcial).Length != a.Tamanho) throw new Exception("download incompleto de " + a.Nome);
                    if (File.Exists(destino)) File.Delete(destino);
                    File.Move(parcial, destino);
                    feito += a.Tamanho;
                    sessaoBase += a.Tamanho;
                }

                _barra.Style = ProgressBarStyle.Marquee;
                _estado.Text = usarPatch ? "Aplicando a atualização..." : "Instalando...";
                // 08/12: instala para o usuário, sem pedir permissão; só quem já tinha a instalação antiga (C:\Games, com
                // administrador) continua nela, e aí o Windows pede permissão
                bool admin = _inst.Existe && _inst.PorMaquina;
                _detalhe.Text = (admin ? "O Windows vai pedir permissão. " : "") + (usarPatch ? "Leva menos de um minuto." : "Pode levar alguns minutos.");
                var ps = new ProcessStartInfo(Path.Combine(pasta, arquivos[0].Nome), "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /SP- /CLOSEAPPLICATIONS " + (admin ? "/ALLUSERS" : "/CURRENTUSER"))
                { UseShellExecute = true, WorkingDirectory = pasta };
                if (admin) ps.Verb = "runas";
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
                _ocupado = false; _musicaPedida = false;
                _barra.Visible = false;
                _sair.Enabled = true;
                Volume(VolumeAgora());
                Version.TryParse(_manif.Versao ?? "", out var ultima);
                if (ultima != null && _inst.Versao < ultima) { await Verificar(); if (_acao == Acao.Atualizar) await Atualizar(); return; } // completo antigo + patch: segue direto
                Mostrar("Atualizado para " + _inst.Versao, _manif.Notas ?? "", Acao.Jogar, "JOGAR");
            }
            catch (System.ComponentModel.Win32Exception) // permissão negada no UAC
            {
                _ocupado = false; _musicaPedida = false; _barra.Visible = false; _sair.Enabled = true; Volume(VolumeAgora());
                Mostrar("A instalação precisa da permissão do Windows", "Os arquivos já baixados ficam guardados; é só tentar de novo.", Acao.Atualizar, "TENTAR DE NOVO");
            }
            catch (Exception ex)
            {
                _ocupado = false; _musicaPedida = false; _barra.Visible = false; _sair.Enabled = true; Volume(VolumeAgora());
                Mostrar("A atualização não terminou", Curto(ex) + " Os arquivos baixados ficam guardados.", _inst.Existe ? Acao.Atualizar : Acao.Instalar, "TENTAR DE NOVO");
            }
        }

        static void Abrir(string url) { try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); } catch { } }

        protected override bool ProcessDialogKey(Keys k)
        {
            if (k == Keys.Escape && !_ocupado) { Close(); return true; }
            if (k == Keys.Enter && _principal.Enabled) { _principal.PerformClick(); return true; }
            return base.ProcessDialogKey(k);
        }
    }
}
