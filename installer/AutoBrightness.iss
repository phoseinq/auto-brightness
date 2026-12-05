; Auto Brightness installer (English + Persian). Build: installer\build.ps1
#define AppName "Auto Brightness"
#define AppExe "AutoBrightness.exe"
#define FullVersion GetVersionNumbersString(AddBackslash(SourcePath) + "stage\ui\" + AppExe)
; 2.0.0.0 -> 2.0.0, as in the release tag
#define AppVersion Copy(FullVersion, 1, RPos(".", FullVersion) - 1)

[Setup]
AppId={{6E1C0B52-8F0A-4C7D-9A39-2B6C4E51A7D3}
AppName={#AppName}
AppVersion={#AppVersion}
AppPublisher=phoseinq
AppPublisherURL=https://github.com/phoseinq/auto-brightness
DefaultDirName={autopf}\AutoBrightness
DefaultGroupName={#AppName}
DisableProgramGroupPage=yes
PrivilegesRequired=admin
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.19041
OutputDir=out
OutputBaseFilename=AutoBrightness-Setup-{#AppVersion}
UninstallDisplayIcon={app}\ui\{#AppExe}
Compression=lzma2/ultra64
SolidCompression=yes
WizardStyle=modern
ShowLanguageDialog=yes
; preselect English (the first language) instead of following the Windows UI language
LanguageDetectionMethod=none
CloseApplications=force

[Languages]
Name: "en"; MessagesFile: "compiler:Default.isl"
Name: "fa"; MessagesFile: "Farsi.isl"

[CustomMessages]
en.PlaceTitle=Your location
fa.PlaceTitle=مکان شما
en.PlaceDesc=For the night colors: sunrise and sunset are worked out on this PC.
fa.PlaceDesc=برای رنگ شب: زمان طلوع و غروب روی همین کامپیوتر حساب می‌شود.
en.PlaceNote=Pick your city, or a nearby one. Not in the list: type the latitude and longitude. Only whole degrees are kept, encrypted for your Windows account; nothing is sent anywhere.
fa.PlaceNote=شهر خودتان یا یک شهر نزدیک را انتخاب کنید. اگر در فهرست نیست، عرض و طول جغرافیایی را وارد کنید. فقط درجه‌ی کامل نگه داشته می‌شود، رمزگذاری‌شده برای حساب ویندوز شما؛ چیزی به جایی فرستاده نمی‌شود.
en.City=City:
fa.City=شهر:
en.CityAuto=Use the Windows time zone and region
fa.CityAuto=از منطقه زمانی و کشورِ ویندوز استفاده شود
en.CityOther=Other (type below)
fa.CityOther=دیگر (پایین وارد کنید)
en.Lat=Latitude (-90 to 90):
fa.Lat=عرض جغرافیایی:
en.Lon=Longitude (-180 to 180):
fa.Lon=طول جغرافیایی:
en.PlaceBad=Enter both numbers, or leave both empty.
fa.PlaceBad=هر دو عدد را وارد کنید، یا هر دو را خالی بگذارید.
en.Setup=Setting up the service...
fa.Setup=در حال راه‌اندازی سرویس...
en.StartNow=Start Auto Brightness now
fa.StartNow=الان Auto Brightness اجرا شود

[Files]
Source: "stage\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{group}\{#AppName}"; Filename: "{app}\ui\{#AppExe}"
Name: "{group}\{cm:UninstallProgram,{#AppName}}"; Filename: "{uninstallexe}"

[Run]
Filename: "powershell.exe"; Parameters: "-NoProfile -ExecutionPolicy Bypass -File ""{app}\setup.ps1"" -User ""{username}"""; StatusMsg: "{cm:Setup}"; Flags: runhidden waituntilterminated
; DPAPI is per user: the place is saved by the user who runs Setup, not the elevated process
Filename: "{app}\ui\{#AppExe}"; Parameters: "{code:PlaceArgs}"; Check: PlaceGiven; Flags: runasoriginaluser runhidden waituntilterminated
Filename: "{app}\ui\{#AppExe}"; Description: "{cm:StartNow}"; Flags: postinstall nowait runasoriginaluser skipifsilent

[UninstallRun]
Filename: "taskkill.exe"; Parameters: "/F /IM {#AppExe}"; Flags: runhidden; RunOnceId: "Kill"
Filename: "{app}\ui\{#AppExe}"; Parameters: "--reset-color"; Flags: runhidden waituntilterminated; RunOnceId: "Colors"
Filename: "net.exe"; Parameters: "stop AutoBrightness"; Flags: runhidden waituntilterminated; RunOnceId: "Stop"
Filename: "sc.exe"; Parameters: "delete AutoBrightness"; Flags: runhidden waituntilterminated; RunOnceId: "DelSvc"
Filename: "schtasks.exe"; Parameters: "/Delete /TN ""Auto brightness (VEML7700)"" /F"; Flags: runhidden; RunOnceId: "DelTask"

[Code]
var
  PlacePage: TWizardPage;
  CityBox: TNewComboBox;
  LatEdit, LonEdit: TNewEdit;
  CityLat, CityLon: array of String;

procedure AddCity(Name, Lat, Lon: String);
var n: Integer;
begin
  CityBox.Items.Add(Name);
  n := GetArrayLength(CityLat);
  SetArrayLength(CityLat, n + 1); SetArrayLength(CityLon, n + 1);
  CityLat[n] := Lat; CityLon[n] := Lon;
end;

{ item 0: Windows time zone (both fields empty); last item: Other (fields left as typed) }
procedure CityChange(Sender: TObject);
var i: Integer;
begin
  i := CityBox.ItemIndex;
  if i = 0 then begin LatEdit.Text := ''; LonEdit.Text := ''; end
  else if i < CityBox.Items.Count - 1 then begin LatEdit.Text := CityLat[i]; LonEdit.Text := CityLon[i]; end;
end;

function AddLabel(Caption: String; Top: Integer): Integer;
var L: TNewStaticText;
begin
  L := TNewStaticText.Create(PlacePage);
  L.Parent := PlacePage.Surface; L.Top := Top; L.Caption := Caption;
  Result := Top + L.Height + ScaleY(4);
end;

function AddEdit(Top: Integer): TNewEdit;
begin
  Result := TNewEdit.Create(PlacePage);
  Result.Parent := PlacePage.Surface; Result.Top := Top; Result.Width := ScaleX(120);
end;

procedure InitializeWizard();
var Note: TNewStaticText; y: Integer;
begin
  PlacePage := CreateCustomPage(wpSelectDir, CustomMessage('PlaceTitle'), CustomMessage('PlaceDesc'));
  Note := TNewStaticText.Create(PlacePage);
  Note.Parent := PlacePage.Surface; Note.Width := PlacePage.SurfaceWidth; Note.WordWrap := True;
  Note.Caption := CustomMessage('PlaceNote');
  y := AddLabel(CustomMessage('City'), Note.Top + Note.Height + ScaleY(12));
  CityBox := TNewComboBox.Create(PlacePage);
  CityBox.Parent := PlacePage.Surface; CityBox.Top := y; CityBox.Width := ScaleX(300);
  CityBox.Style := csDropDownList; CityBox.DropDownCount := 20; CityBox.OnChange := @CityChange;
  SetArrayLength(CityLat, 0); SetArrayLength(CityLon, 0);
  AddCity(CustomMessage('CityAuto'), '', '');
  { Iran first, then other large cities; ~1 degree is enough for sun times }
  AddCity('Tehran (تهران)', '35.7', '51.4');       AddCity('Mashhad (مشهد)', '36.3', '59.6');
  AddCity('Isfahan (اصفهان)', '32.7', '51.7');     AddCity('Karaj (کرج)', '35.8', '50.9');
  AddCity('Shiraz (شیراز)', '29.6', '52.6');       AddCity('Tabriz (تبریز)', '38.1', '46.3');
  AddCity('Qom (قم)', '34.6', '50.9');             AddCity('Ahvaz (اهواز)', '31.3', '48.7');
  AddCity('Kermanshah (کرمانشاه)', '34.3', '47.1'); AddCity('Urmia (ارومیه)', '37.6', '45.1');
  AddCity('Rasht (رشت)', '37.3', '49.6');          AddCity('Zahedan (زاهدان)', '29.5', '60.9');
  AddCity('Hamadan (همدان)', '34.8', '48.5');      AddCity('Kerman (کرمان)', '30.3', '57.1');
  AddCity('Yazd (یزد)', '31.9', '54.4');           AddCity('Ardabil (اردبیل)', '38.2', '48.3');
  AddCity('Bandar Abbas (بندرعباس)', '27.2', '56.3'); AddCity('Arak (اراک)', '34.1', '49.7');
  AddCity('Zanjan (زنجان)', '36.7', '48.5');       AddCity('Sanandaj (سنندج)', '35.3', '47.0');
  AddCity('Qazvin (قزوین)', '36.3', '50.0');       AddCity('Gorgan (گرگان)', '36.8', '54.4');
  AddCity('Sari (ساری)', '36.6', '53.1');          AddCity('Bushehr (بوشهر)', '29.0', '50.8');
  AddCity('Khorramabad (خرم‌آباد)', '33.5', '48.4'); AddCity('Birjand (بیرجند)', '32.9', '59.2');
  AddCity('Semnan (سمنان)', '35.6', '53.4');       AddCity('Bojnurd (بجنورد)', '37.5', '57.3');
  AddCity('Shahrekord (شهرکرد)', '32.3', '50.9');  AddCity('Yasuj (یاسوج)', '30.7', '51.6');
  AddCity('Ilam (ایلام)', '33.6', '46.4');
  AddCity('Istanbul', '41.0', '29.0');   AddCity('Dubai', '25.2', '55.3');     AddCity('Baghdad', '33.3', '44.4');
  AddCity('Kabul', '34.5', '69.2');      AddCity('Riyadh', '24.7', '46.7');    AddCity('Cairo', '30.0', '31.2');
  AddCity('Moscow', '55.8', '37.6');     AddCity('London', '51.5', '-0.1');    AddCity('Paris', '48.9', '2.4');
  AddCity('Berlin', '52.5', '13.4');     AddCity('Amsterdam', '52.4', '4.9');  AddCity('Stockholm', '59.3', '18.1');
  AddCity('Madrid', '40.4', '-3.7');     AddCity('Rome', '41.9', '12.5');      AddCity('Delhi', '28.6', '77.2');
  AddCity('Mumbai', '19.1', '72.9');     AddCity('Beijing', '39.9', '116.4');  AddCity('Shanghai', '31.2', '121.5');
  AddCity('Tokyo', '35.7', '139.7');     AddCity('Seoul', '37.6', '127.0');    AddCity('Singapore', '1.4', '103.8');
  AddCity('Sydney', '-33.9', '151.2');   AddCity('New York', '40.7', '-74.0'); AddCity('Toronto', '43.7', '-79.4');
  AddCity('Chicago', '41.9', '-87.6');   AddCity('Los Angeles', '34.1', '-118.2'); AddCity('Mexico City', '19.4', '-99.1');
  AddCity('Sao Paulo', '-23.6', '-46.6'); AddCity('Johannesburg', '-26.2', '28.0');
  AddCity(CustomMessage('CityOther'), '', '');
  CityBox.ItemIndex := 0;
  y := AddLabel(CustomMessage('Lat'), CityBox.Top + CityBox.Height + ScaleY(14));
  LatEdit := AddEdit(y);
  y := AddLabel(CustomMessage('Lon'), LatEdit.Top + LatEdit.Height + ScaleY(8));
  LonEdit := AddEdit(y);
end;

function PlaceGiven(): Boolean;
begin
  Result := (Trim(LatEdit.Text) <> '') and (Trim(LonEdit.Text) <> '');
end;

function PlaceArgs(Param: String): String;
begin
  Result := '--place ' + Trim(LatEdit.Text) + ' ' + Trim(LonEdit.Text);
end;

{ digits, one leading minus, one dot: the app checks the range }
function IsNumber(S: String): Boolean;
var i, Dots: Integer;
begin
  S := Trim(S);
  Result := S <> '';
  Dots := 0;
  for i := 1 to Length(S) do
    if S[i] = '.' then Dots := Dots + 1
    else if not (((S[i] >= '0') and (S[i] <= '9')) or ((S[i] = '-') and (i = 1))) then Result := False;
  if Dots > 1 then Result := False;
end;

function NextButtonClick(CurPageID: Integer): Boolean;
var a, b: String;
begin
  Result := True;
  if CurPageID = PlacePage.ID then
  begin
    a := Trim(LatEdit.Text); b := Trim(LonEdit.Text);
    if not (((a = '') and (b = '')) or (IsNumber(a) and IsNumber(b))) then
    begin
      MsgBox(CustomMessage('PlaceBad'), mbError, MB_OK);
      Result := False;
    end;
  end;
end;

{ files in use: the service runs the engine, the tray app runs from ui\ }
function PrepareToInstall(var NeedsRestart: Boolean): String;
var Code: Integer;
begin
  Exec('net.exe', 'stop AutoBrightness', '', SW_HIDE, ewWaitUntilTerminated, Code);
  Exec('taskkill.exe', '/F /IM {#AppExe}', '', SW_HIDE, ewWaitUntilTerminated, Code);
  Result := '';
end;
