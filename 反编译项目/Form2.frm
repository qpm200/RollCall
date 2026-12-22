VERSION 5.00
Begin VB.Form Form2
  Caption = "作弊"
  BackColor = &H80000003&
  ScaleMode = 1
  AutoRedraw = False
  FontTransparent = True
  BorderStyle = 0 'None
  Icon = "Form2.frx":0000
  LinkTopic = "Form2"
  MaxButton = 0   'False
  MinButton = 0   'False
  ClientLeft = 0
  ClientTop = 0
  ClientWidth = 3840
  ClientHeight = 6735
  ShowInTaskbar = 0   'False
  StartUpPosition = 2 'CenterScreen
  Begin VB.CommandButton Command2
    Left = 2400
    Top = 120
    Width = 495
    Height = 495
    TabIndex = 12
    Picture = "Form2.frx":0CCA
    Style = 1
  End
  Begin VB.ComboBox Combo9
    BackColor = &HC0FFC0&
    Left = 2400
    Top = 4800
    Width = 855
    Height = 300
    TabIndex = 11
  End
  Begin VB.ComboBox Combo8
    BackColor = &HC0FFC0&
    Left = 2400
    Top = 4320
    Width = 855
    Height = 300
    TabIndex = 10
  End
  Begin VB.ComboBox Combo7
    BackColor = &HC0FFC0&
    Left = 2400
    Top = 3840
    Width = 855
    Height = 300
    TabIndex = 9
  End
  Begin VB.ComboBox Combo6
    BackColor = &HC0FFC0&
    Left = 2400
    Top = 3360
    Width = 855
    Height = 300
    TabIndex = 8
  End
  Begin VB.ComboBox Combo5
    BackColor = &HC0FFC0&
    Left = 2400
    Top = 2880
    Width = 855
    Height = 300
    TabIndex = 7
  End
  Begin VB.ComboBox Combo4
    BackColor = &HC0FFC0&
    Left = 2400
    Top = 2400
    Width = 855
    Height = 300
    TabIndex = 6
  End
  Begin VB.CommandButton Command3
    Caption = "放弃作弊并隐藏"
    Left = 2160
    Top = 5760
    Width = 1575
    Height = 375
    TabIndex = 5
  End
  Begin VB.ComboBox Combo3
    BackColor = &HC0FFC0&
    Left = 2400
    Top = 1920
    Width = 855
    Height = 300
    TabIndex = 4
  End
  Begin VB.ComboBox Combo2
    BackColor = &HC0FFC0&
    Left = 2400
    Top = 1440
    Width = 855
    Height = 300
    TabIndex = 3
  End
  Begin VB.ComboBox Combo1
    BackColor = &HC0FFC0&
    Left = 2400
    Top = 960
    Width = 855
    Height = 300
    TabIndex = 2
  End
  Begin VB.CommandButton Command1
    Caption = "保存更改并隐藏"
    Left = 2160
    Top = 6240
    Width = 1575
    Height = 375
    TabIndex = 1
  End
  Begin VB.ListBox List1
    BackColor = &HC0FFFF&
    Left = 75
    Top = 90
    Width = 1935
    Height = 6540
    TabIndex = 0
  End
  Begin VB.Label Label1
    Caption = "9"
    Index = 8
    Left = 3360
    Top = 4830
    Width = 150
    Height = 285
    TabIndex = 21
    AutoSize = -1  'True
    BackStyle = 0 'Transparent
    BeginProperty Font
      Name = "宋体"
      Size = 14.25
      Charset = 134
      Weight = 400
      Underline = 0 'False
      Italic = 0 'False
      Strikethrough = 0 'False
    EndProperty
  End
  Begin VB.Label Label1
    Caption = "8"
    Index = 7
    Left = 3360
    Top = 4350
    Width = 150
    Height = 285
    TabIndex = 20
    AutoSize = -1  'True
    BackStyle = 0 'Transparent
    BeginProperty Font
      Name = "宋体"
      Size = 14.25
      Charset = 134
      Weight = 400
      Underline = 0 'False
      Italic = 0 'False
      Strikethrough = 0 'False
    EndProperty
  End
  Begin VB.Label Label1
    Caption = "7"
    Index = 6
    Left = 3360
    Top = 3870
    Width = 150
    Height = 285
    TabIndex = 19
    AutoSize = -1  'True
    BackStyle = 0 'Transparent
    BeginProperty Font
      Name = "宋体"
      Size = 14.25
      Charset = 134
      Weight = 400
      Underline = 0 'False
      Italic = 0 'False
      Strikethrough = 0 'False
    EndProperty
  End
  Begin VB.Label Label1
    Caption = "6"
    Index = 5
    Left = 3360
    Top = 3390
    Width = 150
    Height = 285
    TabIndex = 18
    AutoSize = -1  'True
    BackStyle = 0 'Transparent
    BeginProperty Font
      Name = "宋体"
      Size = 14.25
      Charset = 134
      Weight = 400
      Underline = 0 'False
      Italic = 0 'False
      Strikethrough = 0 'False
    EndProperty
  End
  Begin VB.Label Label1
    Caption = "5"
    Index = 4
    Left = 3360
    Top = 2910
    Width = 150
    Height = 285
    TabIndex = 17
    AutoSize = -1  'True
    BackStyle = 0 'Transparent
    BeginProperty Font
      Name = "宋体"
      Size = 14.25
      Charset = 134
      Weight = 400
      Underline = 0 'False
      Italic = 0 'False
      Strikethrough = 0 'False
    EndProperty
  End
  Begin VB.Label Label1
    Caption = "4"
    Index = 3
    Left = 3360
    Top = 2430
    Width = 150
    Height = 285
    TabIndex = 16
    AutoSize = -1  'True
    BackStyle = 0 'Transparent
    BeginProperty Font
      Name = "宋体"
      Size = 14.25
      Charset = 134
      Weight = 400
      Underline = 0 'False
      Italic = 0 'False
      Strikethrough = 0 'False
    EndProperty
  End
  Begin VB.Label Label1
    Caption = "3"
    Index = 2
    Left = 3360
    Top = 1950
    Width = 150
    Height = 285
    TabIndex = 15
    AutoSize = -1  'True
    BackStyle = 0 'Transparent
    BeginProperty Font
      Name = "宋体"
      Size = 14.25
      Charset = 134
      Weight = 400
      Underline = 0 'False
      Italic = 0 'False
      Strikethrough = 0 'False
    EndProperty
  End
  Begin VB.Label Label1
    Caption = "2"
    Index = 1
    Left = 3360
    Top = 1470
    Width = 150
    Height = 285
    TabIndex = 14
    AutoSize = -1  'True
    BackStyle = 0 'Transparent
    BeginProperty Font
      Name = "宋体"
      Size = 14.25
      Charset = 134
      Weight = 400
      Underline = 0 'False
      Italic = 0 'False
      Strikethrough = 0 'False
    EndProperty
  End
  Begin VB.Label Label1
    Caption = "1"
    Index = 0
    Left = 3360
    Top = 990
    Width = 150
    Height = 285
    TabIndex = 13
    AutoSize = -1  'True
    BackStyle = 0 'Transparent
    BeginProperty Font
      Name = "宋体"
      Size = 14.25
      Charset = 134
      Weight = 400
      Underline = 0 'False
      Italic = 0 'False
      Strikethrough = 0 'False
    EndProperty
  End
End

Attribute VB_Name = "Form2"


Private Sub Form_Load() '40B840
  loc_0040B95A: global_60 = FreeFile(10)
  loc_0040B970: Open Global.App.EXEName & ".txt" For Input As #global_60 Len = -1
  loc_0040B981: var_8010 = EOF(global_60)
  loc_0040B98A: If var_8010 = 0 Then
  loc_0040B999:   Line Input #global_60, global_56
  loc_0040BA6C:   Form2.List1.AddItem CStr(Form2.List1.ListCount(1)) & "  " & global_56, 10
  loc_0040BB3C:   Form2.Combo1.AddItem CStr(Form2.List1.ListCount), 10
  loc_0040BC01:   Form2.Combo2.AddItem CStr(Form2.List1.ListCount), 10
  loc_0040BCC6:   Form2.Combo3.AddItem CStr(Form2.List1.ListCount), 10
  loc_0040BD8B:   Form2.Combo4.AddItem CStr(Form2.List1.ListCount), 10
  loc_0040BE50:   Form2.Combo5.AddItem CStr(Form2.List1.ListCount), 10
  loc_0040BF15:   Form2.Combo6.AddItem CStr(Form2.List1.ListCount), 10
  loc_0040BFDA:   Form2.Combo7.AddItem CStr(Form2.List1.ListCount), 10
  loc_0040C09F:   Form2.Combo8.AddItem CStr(Form2.List1.ListCount), 10
  loc_0040C164:   Form2.Combo9.AddItem CStr(Form2.List1.ListCount), 10
  loc_0040C1A0:   GoTo loc_0040B97C
  loc_0040C1A5: End If
  loc_0040C1AA: Close #global_60
  loc_0040C1B8: GoTo loc_0040C1EB
  loc_0040C1EA: Exit Sub
  loc_0040C1EB: ' Referenced from: 0040C1B8
End Sub

Private Sub Command1_Click() '40B350
  loc_0040B3B1: var_8008 = Form2.Hide
End Sub

Private Sub Command2_Click() '40B400
  loc_0040B48F: var_8008 = "    说明：你可以指定九个内定人选，将他们的名字所对应的序号选填入右边的组合框内即可。" & "每个组合框对应于键盘上的相应数字键。在点名过程中悄悄按下你指定的那人所对应的数字键即可。" & "如果想在点名时取消作弊，按下数字键 0 即可。"
  loc_0040B4AC: MsgBox(var_8008, 0, 10, 10, 10)
  loc_0040B4DE: GoTo loc_0040B505
  loc_0040B504: Exit Sub
  loc_0040B505: ' Referenced from: 0040B4DE
End Sub

Private Sub Command3_Click() '40B530
  Dim var_18 As Variant
  loc_0040B597: Form2.Combo1.Text = global_0040595C
  loc_0040B5CE: Set var_18 = Form2.Combo2
  loc_0040B5D8: var_1C = var_18
  loc_0040B5DB: var_18.Text = global_0040595C
  loc_0040B60F: Set var_18 = Form2.Combo3
  loc_0040B619: var_1C = var_18
  loc_0040B61C: var_18.Text = global_0040595C
  loc_0040B650: Set var_18 = Form2.Combo4
  loc_0040B65A: var_1C = var_18
  loc_0040B65D: var_18.Text = global_0040595C
  loc_0040B691: Set var_18 = Form2.Combo5
  loc_0040B69B: var_1C = var_18
  loc_0040B69E: var_18.Text = global_0040595C
  loc_0040B6D2: Set var_18 = Form2.Combo6
  loc_0040B6DC: var_1C = var_18
  loc_0040B6DF: var_18.Text = global_0040595C
  loc_0040B713: Set var_18 = Form2.Combo7
  loc_0040B71D: var_1C = var_18
  loc_0040B720: var_18.Text = global_0040595C
  loc_0040B754: Set var_18 = Form2.Combo8
  loc_0040B75E: var_1C = var_18
  loc_0040B761: var_18.Text = global_0040595C
  loc_0040B7A1: Form2.Combo9.Text = global_0040595C
  loc_0040B7E6: var_8008 = Form2.Hide
  loc_0040B810: GoTo loc_0040B81C
  loc_0040B81B: Exit Sub
  loc_0040B81C: ' Referenced from: 0040B810
End Sub
