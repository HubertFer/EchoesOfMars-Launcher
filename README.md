# Echoes of Mars · Launcher

Launcher e instaladores do **Echoes of Mars** (Technical Preview), da Ravelock Studios.

## Como usar
1. Baixe o `EchoesOfMarsLauncher.exe` do [último release](../../releases/latest).
2. Abra. Ele procura a versão mais nova e mostra **INSTALAR**, **ATUALIZAR** ou **JOGAR**.
3. Não precisa de administrador: o jogo fica em `%LOCALAPPDATA%\Programs\Echoes of Mars` e o instalador cria o atalho
   **Echoes of Mars** na área de trabalho e no menu Iniciar, que sempre abre o launcher (ele confere a versão antes de
   jogar).

O progresso salvo fica em `%LOCALAPPDATA%\EchoesOfMars\SaveGames` e não é apagado ao instalar ou atualizar.

Funciona com mouse, teclado (Enter / Esc) ou controle (A confirma, B sai). A capa e a música do menu do jogo tocam
no launcher (o botão de alto-falante, em cima à direita, deixa mudo e o launcher lembra). Precisa do Windows 10 ou 11 (usa o .NET
Framework 4.8 que já vem no Windows).

## Como funciona
Cada release tem um `versao.json`:

```json
{ "versao": "0.3.12", "completo": ["EchoesOfMars_Setup_0.3.12.exe", "EchoesOfMars_Setup_0.3.12-1.bin"],
  "patch": "", "patch_de": [], "launcher": "1.0.0", "notas": "..." }
```

- Versão instalada = a que o instalador registrou no Windows.
- Se a versão instalada está em `patch_de`, baixa só o patch; senão, o instalador completo.
- Os arquivos vão para `%LOCALAPPDATA%\EchoesOfMars\Atualizacoes\<versão>` (download interrompido continua do arquivo
  que faltava) e o instalador roda em modo silencioso.

## Compilar
`dotnet build -c Release` em `src/` (SDK do .NET; o alvo é .NET Framework 4.8).
Teste sem janela: `EchoesOfMarsLauncher.exe --teste resultado.txt` (só verifica, não baixa nada); com `--teste foto.png`
grava a foto da janela.

## Créditos
Capa do jogo; música "The Devil's Confidant" (Free Cyber Metal Music Pack, uso livre); fontes Orbitron e Rajdhani
(SIL Open Font License, textos em `src/Recursos/OFL-*.txt`).
