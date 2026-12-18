{ Obsidian-Emerald visual layer with in-place Fade-Left page transitions.
  The native Inno Setup wizard still owns navigation, errors, silent mode, and install state. }
type
  TSetupContrast = record
    Size: LongWord;
    Flags: LongWord;
    Scheme: LongWord;
  end;

  TAnimControlSlot = record
    Control: TControl;
    BaseLeft: Integer;
  end;

function CreateRoundRectRgn(X1, Y1, X2, Y2, Width, Height: Integer): LongWord;
  external 'CreateRoundRectRgn@gdi32.dll stdcall';
function DeleteObject(Handle: LongWord): Boolean;
  external 'DeleteObject@gdi32.dll stdcall';
function SetWindowRgn(Wnd, Region: LongWord; Redraw: Boolean): Integer;
  external 'SetWindowRgn@user32.dll stdcall';
function SetTimer(Wnd, Id: LongWord; Period: LongWord; Callback: Longint): LongWord;
  external 'SetTimer@user32.dll stdcall';
function KillTimer(Wnd, Id: LongWord): Boolean;
  external 'KillTimer@user32.dll stdcall';
function GetWindowLongW(Wnd: LongWord; Index: Integer): Longint;
  external 'GetWindowLongW@user32.dll stdcall';
function SetWindowLongW(Wnd: LongWord; Index: Integer; Value: Longint): Longint;
  external 'SetWindowLongW@user32.dll stdcall';
function SetLayeredWindowAttributes(Wnd: LongWord; Key: LongWord; Alpha: Byte; Flags: LongWord): Boolean;
  external 'SetLayeredWindowAttributes@user32.dll stdcall';
function QueryAnimations(Action, Param: LongWord; var Value: Integer; Flags: LongWord): Boolean;
  external 'SystemParametersInfoW@user32.dll stdcall';
function QueryContrast(Action, Param: LongWord; var Value: TSetupContrast; Flags: LongWord): Boolean;
  external 'SystemParametersInfoW@user32.dll stdcall';

const
  { IDMLite Obsidian-Emerald Dark Palette (Win32 BGR: $BBGGRR) }
  SurfaceColor      = $14110F; { #0F1114 WindowBgColor }
  HeaderBgColor     = $191512; { #121519 HeaderBgColor }
  PanelBgColor      = $1C1815; { #15181C PanelBgColor }
  CardBgColor       = $251F1B; { #1B1F25 CardBgColor }
  InputBgColor      = $221C18; { #181C22 InputBgColor }
  BorderLineColor   = $322A25; { #252A32 BorderColor }
  TrackColor        = $302823; { #232830 ProgressTrackColor }
  TextPrimaryColor  = $F9F5F2; { #F2F5F9 TextColor }
  MutedColor        = $AC9E94; { #949EAC TextSecondaryColor }
  DimTextColor      = $7D6E64; { #646E7D TextMutedColor }
  AccentColor       = $6BE62C; { #2CE66B Emerald AccentColor }
  AccentMidColor    = $439B1D; { Mid emerald trail }
  AccentDimColor    = $2C5A1A; { Subtle emerald glow }
  SuccessColor      = $6BE62C; { #2CE66B SuccessColor }

  TransTotalFrames  = 14;
  TransSlidePixels  = 34;

var
  Ring, Gauge, FinishMark, StepTrackBar, BorderCanvas, StatusDot: TBitmapImage;
  InstallStatus, InstallPercent, VersionMark: TNewStaticText;
  HeaderDivider, FooterDivider: TBevel;
  AnimationTimer: LongWord;
  CurrentPage, SpinnerTick, SpinnerFrame, TransFrame, LabelFade, PercentDone, LastGaugePercent: Integer;
  CurrentStepWidth, TargetStepWidth: Integer;
  UseVisuals, AnimateVisuals, IsDragging: Boolean;
  NextStatus: string;
  ActiveAnimSlots: array of TAnimControlSlot;

function ClampByte(V: Integer): Byte;
begin
  if V < 0 then V := 0;
  if V > 255 then V := 255;
  Result := V;
end;

function EaseOutCubic(Step, Total: Integer): Extended;
var
  T, Inv: Extended;
begin
  if Total <= 0 then
  begin
    Result := 1.0;
    Exit;
  end;
  if Step >= Total then
  begin
    Result := 1.0;
    Exit;
  end;
  if Step <= 0 then
  begin
    Result := 0.0;
    Exit;
  end;
  T := Step / Total;
  Inv := 1.0 - T;
  Result := 1.0 - (Inv * Inv * Inv);
end;

function BlendColor(C1, C2: TColor; Fraction: Extended): TColor;
var
  R1, G1, B1, R2, G2, B2, R, G, B: Integer;
begin
  if Fraction <= 0.0 then begin Result := C1; Exit; end;
  if Fraction >= 1.0 then begin Result := C2; Exit; end;
  R1 := C1 and $FF; G1 := (C1 shr 8) and $FF; B1 := (C1 shr 16) and $FF;
  R2 := C2 and $FF; G2 := (C2 shr 8) and $FF; B2 := (C2 shr 16) and $FF;
  R := Round(R1 + (R2 - R1) * Fraction);
  G := Round(G1 + (G2 - G1) * Fraction);
  B := Round(B1 + (B2 - B1) * Fraction);
  Result := ClampByte(R) or (ClampByte(G) shl 8) or (ClampByte(B) shl 16);
end;

procedure PaintStepBar;
var
  W, H, FillW: Integer;
  C: TCanvas;
begin
  if StepTrackBar = nil then Exit;
  W := StepTrackBar.Width;
  H := StepTrackBar.Height;
  FillW := CurrentStepWidth;
  if FillW < 0 then FillW := 0;
  if FillW > W then FillW := W;
  C := StepTrackBar.Bitmap.Canvas;
  C.Pen.Style := psClear;
  C.Brush.Color := TrackColor;
  C.Rectangle(0, 0, W + 1, H + 1);
  if FillW > 0 then
  begin
    C.Brush.Color := AccentColor;
    C.Rectangle(0, 0, FillW + 1, H + 1);
  end;
  StepTrackBar.Invalidate;
end;

procedure PaintStatusDot;
var
  S: Integer;
  C: TCanvas;
begin
  if StatusDot = nil then Exit;
  S := StatusDot.Width;
  C := StatusDot.Bitmap.Canvas;
  C.Pen.Style := psClear;
  C.Brush.Color := SurfaceColor;
  C.Rectangle(0, 0, S + 1, S + 1);
  C.Brush.Color := AccentDimColor;
  C.Ellipse(0, 0, S, S);
  C.Brush.Color := AccentColor;
  C.Ellipse(ScaleX(2), ScaleY(2), S - ScaleX(2), S - ScaleY(2));
  StatusDot.Invalidate;
end;

procedure PaintRing(Image: TBitmapImage; Finished: Boolean);
var
  C: TCanvas;
  S, Center, Radius, I, Step, X, Y, R: Integer;
  A: Extended;
begin
  S := Image.Width;
  Center := S div 2;
  Radius := S div 3;
  C := Image.Bitmap.Canvas;
  C.Pen.Style := psClear;
  C.Brush.Color := SurfaceColor;
  C.Rectangle(0, 0, S + 1, S + 1);

  { Soft obsidian-emerald ambient halo }
  for I := 4 downto 0 do
  begin
    R := Radius + I * ScaleX(4);
    if Finished then
      C.Brush.Color := BlendColor(SurfaceColor, AccentDimColor, (5 - I) * 0.14)
    else
      C.Brush.Color := BlendColor(SurfaceColor, CardBgColor, (5 - I) * 0.18);
    C.Ellipse(Center - R, Center - R, Center + R, Center + R);
  end;

  { Base circular track }
  C.Pen.Style := psSolid;
  C.Pen.Width := ScaleX(3);
  C.Pen.Color := TrackColor;
  C.Brush.Style := bsClear;
  C.Ellipse(Center - Radius, Center - Radius, Center + Radius, Center + Radius);
  C.Brush.Style := bsSolid;

  if Finished then
  begin
    C.Pen.Color := SuccessColor;
    C.Pen.Width := ScaleX(3);
    C.Brush.Style := bsClear;
    C.Ellipse(Center - Radius, Center - Radius, Center + Radius, Center + Radius);
    C.Pen.Width := ScaleX(5);
    C.MoveTo(Center - S div 7, Center + ScaleY(1));
    C.LineTo(Center - S div 24, Center + S div 9);
    C.LineTo(Center + S div 6, Center - S div 8);
  end
  else
  begin
    C.Pen.Style := psClear;
    for I := 0 to 11 do
    begin
      Step := (I + SpinnerFrame) mod 12;
      A := Step * 0.5235987756;
      X := Center + Round(Cos(A) * Radius);
      Y := Center + Round(Sin(A) * Radius);
      R := ScaleX(2);
      C.Brush.Color := TrackColor;
      if I >= 5 then C.Brush.Color := AccentDimColor;
      if I >= 8 then begin C.Brush.Color := AccentMidColor; R := ScaleX(3); end;
      if I >= 10 then begin C.Brush.Color := AccentColor; R := ScaleX(3); end;
      C.Ellipse(X - R, Y - R, X + R, Y + R);
    end;
  end;
  Image.Invalidate;
end;

procedure PaintGauge;
var
  W, H, Filled: Integer;
  C: TCanvas;
begin
  if LastGaugePercent = PercentDone then Exit;
  LastGaugePercent := PercentDone;
  W := Gauge.Width;
  H := Gauge.Height;
  Filled := W * PercentDone div 100;
  C := Gauge.Bitmap.Canvas;
  C.Pen.Style := psClear;
  C.Brush.Color := SurfaceColor;
  C.Rectangle(0, 0, W + 1, H + 1);
  C.Brush.Color := TrackColor;
  C.RoundRect(0, 0, W, H, H, H);
  if Filled > 0 then
  begin
    C.Brush.Color := AccentColor;
    C.RoundRect(0, 0, Filled, H, H, H);
  end;
  Gauge.Invalidate;
end;

procedure CenterInstallLabel(LabelControl: TNewStaticText);
begin
  LabelControl.Left := (WizardForm.InstallingPage.ClientWidth - LabelControl.Width) div 2;
end;

procedure RestoreActiveAnimSlots;
var
  I: Integer;
begin
  for I := 0 to GetArrayLength(ActiveAnimSlots) - 1 do
  begin
    if ActiveAnimSlots[I].Control <> nil then
      ActiveAnimSlots[I].Control.Left := ActiveAnimSlots[I].BaseLeft;
  end;
  SetArrayLength(ActiveAnimSlots, 0);
end;

procedure AddAnimSlot(Ctrl: TControl);
var
  N: Integer;
begin
  if (Ctrl = nil) or (not Ctrl.Visible) then Exit;
  if (Ctrl = WizardForm.WizardBitmapImage) or (Ctrl = WizardForm.WizardBitmapImage2) or
     (Ctrl = WizardForm.WizardSmallBitmapImage) then Exit;
  N := GetArrayLength(ActiveAnimSlots);
  SetArrayLength(ActiveAnimSlots, N + 1);
  ActiveAnimSlots[N].Control := Ctrl;
  ActiveAnimSlots[N].BaseLeft := Ctrl.Left;
end;

procedure CollectPageAnimSlots(CurPageID: Integer);
var
  I: Integer;
  Container: TWinControl;
begin
  RestoreActiveAnimSlots;
  if CurPageID = wpWelcome then
    Container := WizardForm.WelcomePage
  else if CurPageID = wpFinished then
    Container := WizardForm.FinishedPage
  else
    Container := WizardForm.InnerNotebook.ActivePage;

  if Container <> nil then
  begin
    for I := 0 to Container.ControlCount - 1 do
      AddAnimSlot(Container.Controls[I]);
  end;

  if (CurPageID <> wpWelcome) and (CurPageID <> wpFinished) then
  begin
    AddAnimSlot(WizardForm.PageNameLabel);
    AddAnimSlot(WizardForm.PageDescriptionLabel);
  end;
end;

procedure ApplyFadeLeftFrame(Frame: Integer);
var
  Ease: Extended;
  Offset, I: Integer;
  Alpha: Byte;
begin
  Ease := EaseOutCubic(Frame, TransTotalFrames);
  Offset := Round(ScaleX(TransSlidePixels) * (1.0 - Ease));
  for I := 0 to GetArrayLength(ActiveAnimSlots) - 1 do
  begin
    if ActiveAnimSlots[I].Control <> nil then
      ActiveAnimSlots[I].Control.Left := ActiveAnimSlots[I].BaseLeft + Offset;
  end;
  Alpha := ClampByte(Round(195.0 + 60.0 * Ease));
  SetLayeredWindowAttributes(WizardForm.Handle, 0, Alpha, 2);
  if Frame >= TransTotalFrames then
  begin
    RestoreActiveAnimSlots;
    SetLayeredWindowAttributes(WizardForm.Handle, 0, 255, 2);
  end;
end;

function GetTargetStepRatio(PageID: Integer): Integer;
begin
  case PageID of
    wpWelcome:             Result := 16;
    wpSelectDir:           Result := 36;
    wpSelectComponents:    Result := 48;
    wpSelectProgramGroup:  Result := 56;
    wpSelectTasks:         Result := 64;
    wpReady:               Result := 78;
    wpInstalling:          Result := 90;
    wpFinished:            Result := 100;
  else
    Result := 50;
  end;
end;

procedure VisualTick(Wnd: LongWord; Msg: LongWord; Id: LongWord; Tick: LongWord);
var
  Diff: Integer;
begin
  { 1. Smooth in-place Fade-Left page transition }
  if TransFrame < TransTotalFrames then
  begin
    TransFrame := TransFrame + 1;
    ApplyFadeLeftFrame(TransFrame);
  end;

  { 2. Smooth top emerald step indicator glide }
  if CurrentStepWidth <> TargetStepWidth then
  begin
    Diff := TargetStepWidth - CurrentStepWidth;
    if (Diff >= -2) and (Diff <= 2) then
      CurrentStepWidth := TargetStepWidth
    else if Diff > 0 then
      CurrentStepWidth := CurrentStepWidth + (Diff div 4) + 1
    else
      CurrentStepWidth := CurrentStepWidth + (Diff div 4) - 1;
    PaintStepBar;
  end;

  { 3. Installing circular spinner & status fade }
  if CurrentPage <> wpInstalling then Exit;
  SpinnerTick := SpinnerTick + 1;
  if (SpinnerTick mod 3) = 0 then
  begin
    SpinnerFrame := (SpinnerFrame + 1) mod 12;
    PaintRing(Ring, False);
    if InstallStatus.Caption <> NextStatus then
    begin
      if LabelFade > 3 then LabelFade := LabelFade - 1;
      if LabelFade <= 3 then
      begin
        InstallStatus.Caption := NextStatus;
        CenterInstallLabel(InstallStatus);
      end;
    end
    else if LabelFade < 10 then LabelFade := LabelFade + 1;
    InstallStatus.Font.Color := BlendColor(SurfaceColor, TextPrimaryColor, LabelFade / 10.0);
  end;
end;

function NewImage(Parent: TWinControl; X, Y, W, H: Integer): TBitmapImage;
begin
  Result := TBitmapImage.Create(WizardForm);
  Result.Parent := Parent;
  Result.SetBounds(X, Y, W, H);
  Result.Bitmap.Width := W;
  Result.Bitmap.Height := H;
end;

function NewStatus(Parent: TWinControl; X, Y, W, H, Size: Integer): TNewStaticText;
begin
  Result := TNewStaticText.Create(WizardForm);
  Result.Parent := Parent;
  Result.AutoSize := True;
  Result.ShowAccelChar := False;
  Result.SetBounds(X, Y, W, H);
  Result.Font.Name := 'Segoe UI';
  Result.Font.Size := Size;
  Result.Font.Color := MutedColor;
end;

procedure StyleWizardSurface;
begin
  WizardForm.Color := SurfaceColor;
  WizardForm.Font.Name := 'Segoe UI';
  WizardForm.Font.Color := TextPrimaryColor;

  WizardForm.MainPanel.Color := HeaderBgColor;

  WizardForm.WelcomePage.Color := SurfaceColor;
  WizardForm.InnerPage.Color := SurfaceColor;
  WizardForm.FinishedPage.Color := SurfaceColor;
  WizardForm.SelectDirPage.Color := SurfaceColor;
  WizardForm.SelectComponentsPage.Color := SurfaceColor;
  WizardForm.SelectProgramGroupPage.Color := SurfaceColor;
  WizardForm.SelectTasksPage.Color := SurfaceColor;
  WizardForm.ReadyPage.Color := SurfaceColor;
  WizardForm.InstallingPage.Color := SurfaceColor;

  WizardForm.WelcomeLabel1.Font.Name := 'Segoe UI';
  WizardForm.WelcomeLabel1.Font.Color := TextPrimaryColor;
  WizardForm.WelcomeLabel2.Font.Name := 'Segoe UI';
  WizardForm.WelcomeLabel2.Font.Color := MutedColor;

  WizardForm.PageNameLabel.Font.Name := 'Segoe UI';
  WizardForm.PageNameLabel.Font.Color := TextPrimaryColor;
  WizardForm.PageDescriptionLabel.Font.Name := 'Segoe UI';
  WizardForm.PageDescriptionLabel.Font.Color := MutedColor;

  WizardForm.FinishedHeadingLabel.Font.Name := 'Segoe UI';
  WizardForm.FinishedHeadingLabel.Font.Color := TextPrimaryColor;
  WizardForm.FinishedLabel.Font.Name := 'Segoe UI';
  WizardForm.FinishedLabel.Font.Color := MutedColor;

  WizardForm.DirEdit.Color := InputBgColor;
  WizardForm.DirEdit.Font.Color := TextPrimaryColor;
  WizardForm.GroupEdit.Color := InputBgColor;
  WizardForm.GroupEdit.Font.Color := TextPrimaryColor;
  WizardForm.ReadyMemo.Color := CardBgColor;
  WizardForm.ReadyMemo.Font.Color := TextPrimaryColor;
  WizardForm.TasksList.Color := SurfaceColor;
  WizardForm.TasksList.Font.Color := TextPrimaryColor;
  WizardForm.RunList.Color := SurfaceColor;
  WizardForm.RunList.Font.Color := TextPrimaryColor;
end;

procedure InitializeWizard;
var
  Contrast: TSetupContrast;
  Animation, W, Mid, S, Style: Integer;
begin
  if WizardSilent then Exit;
  Contrast.Size := SizeOf(Contrast);
  Contrast.Flags := 0;
  Contrast.Scheme := 0;
  if QueryContrast($42, Contrast.Size, Contrast, 0) and ((Contrast.Flags and 1) <> 0) then Exit;

  UseVisuals := True;
  WizardForm.BorderStyle := bsNone;
  StyleWizardSurface;

  { Top emerald animated progress/step rail }
  StepTrackBar := NewImage(WizardForm, 0, 0, WizardForm.ClientWidth, ScaleY(3));
  StepTrackBar.BringToFront;
  CurrentStepWidth := 0;
  TargetStepWidth := WizardForm.ClientWidth * 16 div 100;
  PaintStepBar;

  { Subtle obsidian hairlines separating header & footer }
  HeaderDivider := TBevel.Create(WizardForm);
  HeaderDivider.Parent := WizardForm.MainPanel;
  HeaderDivider.SetBounds(0, WizardForm.MainPanel.Height - 1, WizardForm.MainPanel.Width, 1);
  HeaderDivider.Shape := bsTopLine;

  FooterDivider := TBevel.Create(WizardForm);
  FooterDivider.Parent := WizardForm;
  FooterDivider.SetBounds(0, WizardForm.Bevel.Top, WizardForm.ClientWidth, 1);
  FooterDivider.Shape := bsTopLine;

  { Custom Installing screen (Obsidian-Emerald ring + progress bar) }
  WizardForm.StatusLabel.Visible := False;
  WizardForm.FilenameLabel.Visible := False;
  WizardForm.ProgressGauge.Visible := False;
  W := WizardForm.InstallingPage.ClientWidth;
  Mid := W div 2;
  S := ScaleX(108);
  Ring := NewImage(WizardForm.InstallingPage, Mid - S div 2, ScaleY(10), S, S);
  InstallStatus := NewStatus(WizardForm.InstallingPage, 0, ScaleY(124), W, ScaleY(24), 11);
  InstallStatus.Font.Color := TextPrimaryColor;
  InstallPercent := NewStatus(WizardForm.InstallingPage, 0, ScaleY(152), W, ScaleY(22), 11);
  InstallPercent.Font.Color := AccentColor;
  InstallPercent.Font.Style := [fsBold];
  InstallPercent.Caption := '0%';
  CenterInstallLabel(InstallPercent);
  Gauge := NewImage(WizardForm.InstallingPage, ScaleX(28), ScaleY(182), W - ScaleX(56), ScaleY(6));
  LastGaugePercent := -1;
  NextStatus := CustomMessage('CopyingFiles');
  InstallStatus.Caption := NextStatus;
  CenterInstallLabel(InstallStatus);
  LabelFade := 10;
  PaintRing(Ring, False);
  PaintGauge;

  { Custom Finish checkmark badge }
  S := ScaleX(92);
  FinishMark := NewImage(WizardForm.FinishedPage, ScaleX(36), ScaleY(76), S, S);
  FinishMark.Visible := False;
  PaintRing(FinishMark, True);

  { Footer emerald status dot + version badge }
  StatusDot := NewImage(WizardForm, ScaleX(16), WizardForm.NextButton.Top + ScaleY(9), ScaleX(10), ScaleY(10));
  PaintStatusDot;
  VersionMark := NewStatus(WizardForm, ScaleX(32), WizardForm.NextButton.Top + ScaleY(5), ScaleX(130), ScaleY(18), 9);
  VersionMark.Font.Color := DimTextColor;
  VersionMark.Caption := 'IDMLite  |  v{#MyAppVersion}';

  { Enable 60fps Fade-Left animation timer when OS animations are enabled }
  Animation := 0;
  TransFrame := TransTotalFrames;
  if QueryAnimations($1042, 0, Animation, 0) and (Animation <> 0) then
  begin
    Style := GetWindowLongW(WizardForm.Handle, -20);
    SetWindowLongW(WizardForm.Handle, -20, Style or $80000);
    SetLayeredWindowAttributes(WizardForm.Handle, 0, 255, 2);
    AnimationTimer := SetTimer(WizardForm.Handle, 0, 16, CreateCallback(@VisualTick));
    AnimateVisuals := AnimationTimer <> 0;
  end;
end;

procedure CurPageChanged(CurPageID: Integer);
var
  Region: LongWord;
begin
  if not UseVisuals then Exit;
  CurrentPage := CurPageID;
  Region := CreateRoundRectRgn(0, 0, WizardForm.Width + 1, WizardForm.Height + 1, ScaleX(16), ScaleY(16));
  if (Region <> 0) and (SetWindowRgn(WizardForm.Handle, Region, True) = 0) then DeleteObject(Region);

  TargetStepWidth := WizardForm.ClientWidth * GetTargetStepRatio(CurPageID) div 100;
  if not AnimateVisuals then
  begin
    CurrentStepWidth := TargetStepWidth;
    PaintStepBar;
  end;

  if CurPageID = wpFinished then
  begin
    WizardForm.WizardBitmapImage2.Visible := False;
    FinishMark.Visible := True;
    FinishMark.BringToFront;
  end;

  StepTrackBar.BringToFront;

  if AnimateVisuals then
  begin
    CollectPageAnimSlots(CurPageID);
    TransFrame := 0;
    ApplyFadeLeftFrame(0);
  end;
end;

procedure CurInstallProgressChanged(CurProgress, MaxProgress: Integer);
begin
  if (not UseVisuals) or (MaxProgress <= 0) then Exit;
  PercentDone := Round(100.0 * CurProgress / MaxProgress);
  if PercentDone < 0 then PercentDone := 0;
  if PercentDone > 100 then PercentDone := 100;
  InstallPercent.Caption := IntToStr(PercentDone) + '%';
  CenterInstallLabel(InstallPercent);
  PaintGauge;
  if WizardForm.StatusLabel.Caption <> '' then
    NextStatus := WizardForm.StatusLabel.Caption;
  if not AnimateVisuals then
  begin
    InstallStatus.Caption := NextStatus;
    CenterInstallLabel(InstallStatus);
  end;
end;

procedure DeinitializeSetup;
begin
  RestoreActiveAnimSlots;
  if AnimationTimer <> 0 then KillTimer(WizardForm.Handle, AnimationTimer);
end;
