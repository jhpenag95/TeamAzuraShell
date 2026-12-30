; Instalador de Azura Shell (Inno Setup 6). Compilar:  ISCC.exe installer\AzuraShell.iss
; Antes: dotnet publish -c Release -o ..\dist   (genera dist\AzuraShell.exe)
;
; - Instalación por usuario, sin administrador: %LOCALAPPDATA%\Programs\Azura Shell
; - Acceso en el menú Inicio (y en el escritorio, opcional) y entrada en «Aplicaciones instaladas»
; - Actualizar: cierra Azura, reemplaza el programa y la vuelve a abrir; la configuración no se toca
; - Desinstalar: cierra Azura, deja Windows como estaba (como «Quitar el tema»), quita el inicio con Windows
;   y pregunta si borrar también la configuración y los fondos propios (por defecto se conservan)

#define AppName "Azura Shell"
#define AppExe "AzuraShell.exe"
#define Dist "..\..\dist"
#define AppVersion GetVersionNumbersString(Dist + "\" + AppExe)

[Setup]
AppId={{901A0EFA-CE94-4FBE-A05E-D05BA22CC2B5}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher=Azura Shell
DefaultDirName={autopf}\{#AppName}
DefaultGroupName={#AppName}
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.19041
OutputDir=..\..\instalador
OutputBaseFilename=Instalar Azura Shell {#AppVersion}
SetupIconFile=..\Assets\azura.ico
UninstallDisplayIcon={app}\{#AppExe}
UninstallDisplayName={#AppName}
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
CloseApplications=yes
RestartApplications=no
SetupLogging=yes

[Languages]
Name: "es"; MessagesFile: "compiler:Languages\Spanish.isl"

[Tasks]
Name: "escritorio"; Description: "Crear un acceso en el escritorio"; GroupDescription: "Accesos:"; Flags: unchecked

[Files]
Source: "{#Dist}\{#AppExe}"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\docs\LEEME.md"; DestDir: "{app}"; DestName: "LEEME - Azura Shell.md"; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\{#AppName}"; Filename: "{app}\{#AppExe}"
Name: "{autoprograms}\Léeme de Azura Shell"; Filename: "{app}\LEEME - Azura Shell.md"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExe}"; Tasks: escritorio

[Run]
Filename: "{app}\{#AppExe}"; Description: "Abrir Azura Shell"; Flags: postinstall nowait skipifsilent
; actualización silenciosa: vuelve a quedar en marcha en la bandeja
Filename: "{app}\{#AppExe}"; Parameters: "--bandeja"; Flags: nowait skipifnotsilent

[UninstallRun]
Filename: "{app}\{#AppExe}"; Parameters: "--salir"; Flags: runhidden waituntilterminated; RunOnceId: "CerrarAzura"
Filename: "{app}\{#AppExe}"; Parameters: "--desinstalar"; Flags: runhidden waituntilterminated; RunOnceId: "RestaurarWindows"
; seguro extra: íconos de Windows aunque falte el respaldo de Azura
Filename: "{app}\{#AppExe}"; Parameters: "--limpiar-iconos"; Flags: runhidden waituntilterminated; RunOnceId: "LimpiarIconos"

[UninstallDelete]
; todo lo que quede en la carpeta del programa (archivos que Azura creó o que estaban en uso)
Type: filesandordirs; Name: "{app}"

[Code]
const
  WaitMs = 8000;

{ Cierra cualquier Azura en marcha (también una copia en otra carpeta): la orden --salir avisa a la instancia
  abierta por su evento con nombre, sea cual sea su ruta. }
procedure CloseAzura(const Exe: String);
var
  Code: Integer;
begin
  if FileExists(Exe) then
  begin
    Exec(Exe, '--salir', '', SW_HIDE, ewWaitUntilTerminated, Code);
    Sleep(WaitMs);
  end;
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  Result := '';
  if FileExists(ExpandConstant('{app}\{#AppExe}')) then
    CloseAzura(ExpandConstant('{app}\{#AppExe}'))
  else
  begin
    { primera instalación: puede haber una copia suelta abierta (p. ej. la de dist) }
    ExtractTemporaryFile('{#AppExe}');
    CloseAzura(ExpandConstant('{tmp}\{#AppExe}'));
  end;
end;

procedure DelTree2(const Dir: String);
begin
  if DirExists(Dir) then DelTree(Dir, True, True, True);
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  Local: String;
  I: Integer;
begin
  if CurUninstallStep <> usPostUninstall then Exit;
  { Azura acaba de cerrarse: Windows puede tardar un momento en soltar el .exe. Se reintenta hasta ~15 s
    para que la carpeta del programa no quede con archivos sueltos }
  for I := 1 to 30 do
  begin
    if not DirExists(ExpandConstant('{app}')) then Break;
    DelTree(ExpandConstant('{app}'), True, True, True);
    if not FileExists(ExpandConstant('{app}\{#AppExe}')) then Break;
    Sleep(500);
  end;
  Local := ExpandConstant('{localappdata}\AzuraShell');
  { recursos que Azura extrae de su .exe (se regeneran al reinstalar) }
  DelTree2(Local + '\Wallpapers');
  DelTree2(Local + '\Cursors');
  DelTree2(Local + '\Sounds');
  DelTree2(Local + '\Videos');
  DeleteFile(Local + '\version.txt');
  if (not UninstallSilent) and
     (MsgBox('¿Borrar también tu configuración de Azura Shell y los fondos que añadiste?' + #13#10 + #13#10 +
             'Si vas a reinstalarlo, elige «No» para conservarla.', mbConfirmation, MB_YESNO or MB_DEFBUTTON2) = IDYES) then
  begin
    DelTree2(ExpandConstant('{userappdata}\AzuraShell'));
    DelTree2(Local);
  end;
end;
