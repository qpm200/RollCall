VERSION 5.00
Begin VB.Form Dialog
  Caption = "请键入新标题"
  ScaleMode = 1
  AutoRedraw = False
  FontTransparent = True
  BorderStyle = 3 'Fixed Dialog
  'Icon = n/a
  LinkTopic = "Form1"
  MaxButton = 0   'False
  MinButton = 0   'False
  ClientLeft = 2760
  ClientTop = 3750
  ClientWidth = 6030
  ClientHeight = 1065
  ShowInTaskbar = 0   'False
  Begin VB.TextBox Text1
    Left = 120
    Top = 360
    Width = 4455
    Height = 375
    TabIndex = 2
  End
  Begin VB.CommandButton CancelButton
    Caption = "取消"
    Left = 4680
    Top = 600
    Width = 1215
    Height = 375
    TabIndex = 1
  End
  Begin VB.CommandButton OKButton
    Caption = "确定"
    Left = 4680
    Top = 120
    Width = 1215
    Height = 375
    TabIndex = 0
  End
End

Attribute VB_Name = "Dialog"


Private Sub CancelButton_Click() '40C220
  loc_0040C281: var_8008 = Dialog.Hide
End Sub

Private Sub OKButton_Click() '40C2D0
  Dim var_1C As Variant
  loc_0040C345: Set var_1C = Dialog.Text1
  loc_0040C379: var_1C.Caption = var_1C.Text
  loc_0040C3AB: GoTo loc_0040C3C0
  loc_0040C3BF: Exit Sub
  loc_0040C3C0: ' Referenced from: 0040C3AB
End Sub
