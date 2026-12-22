VERSION 5.00
Begin VB.Form form1
  Caption = "随机点名助手"
  BackColor = &HC0FFFF&
  ScaleMode = 1
  AutoRedraw = False
  FontTransparent = True
  BorderStyle = 1 'Fixed Single
  Icon = "form1.frx":0000
  LinkTopic = "Form1"
  MaxButton = 0   'False
  MinButton = 0   'False
  ClientLeft = 45
  ClientTop = 435
  ClientWidth = 7410
  ClientHeight = 1080
  StartUpPosition = 2 'CenterScreen
  Begin VB.Timer Timer2
    Interval = 1000
    Left = 5880
    Top = 0
  End
  Begin VB.CommandButton Command1
    Caption = "点"
    Left = 6960
    Top = 600
    Width = 375
    Height = 360
    TabIndex = 0
    Picture = "form1.frx":1CCA
  End
  Begin VB.Timer Timer1
    Interval = 50
    Left = 6360
    Top = 0
  End
  Begin VB.Label Label2
    Caption = "准备点名"
    BackColor = &HFFC0C0&
    Left = 1800
    Top = 120
    Width = 3375
    Height = 840
    TabIndex = 2
    Alignment = 2 'Center
    AutoSize = -1  'True
    BeginProperty Font
      Name = "宋体"
      Size = 42
      Charset = 134
      Weight = 400
      Underline = 0 'False
      Italic = 0 'False
      Strikethrough = 0 'False
    EndProperty
  End
  Begin VB.Label Label1
    Caption = "0"
    Left = 6840
    Top = 0
    Width = 255
    Height = 435
    Visible = 0   'False
    TabIndex = 1
    Alignment = 2 'Center
    AutoSize = -1  'True
    BeginProperty Font
      Name = "宋体"
      Size = 21.75
      Charset = 134
      Weight = 400
      Underline = 0 'False
      Italic = 0 'False
      Strikethrough = 0 'False
    EndProperty
  End
  Begin VB.Menu file
    Visible = 0   'False
    Caption = "文件"
    Begin VB.Menu homepage
      Caption = "访问主页"
    End
    Begin VB.Menu changetitle
      Caption = "改变标题"
    End
  End
End

Attribute VB_Name = "form1"

'VA: 4056F4
Private Declare Function SetWindowPos Lib "user32" (ByVal hwnd As Long, ByVal hWndInsertAfter As Long, ByVal x As Long, ByVal y As Long, ByVal cx As Long, ByVal cy As Long, ByVal wFlags As Long) As Long
'VA: 4056AC
Private Declare Function GetCursorPos Lib "user32" (lpPoint As POINTAPI) As Long

Private Type UDT_1_00405660
  bStruc(8) As Byte ' String fields: 0
End Type


Private Sub Timer2_Timer() '4098E0
  Dim var_AC As Global
  Dim var_B4 As Screen
  Dim var_B0 As Global
  Dim var_B8 As Screen
  loc_00409945: On Error Resume Next
  loc_00409959: var_8004 = GetCursorPos(global_108)
  loc_00409980: var_AC = Me.Top
  loc_004099E7: var_9C = Me.Top
  loc_004099EC: var_AC = var_9C
  loc_00409A35: var_A0 = Me.Width
  loc_00409A3D: var_B0 = var_A0
  loc_00409A89: var_A4 = Me.Left
  loc_00409A8E: var_B4 = var_A4
  loc_00409AD7: var_A8 = Me.Left
  loc_00409ADC: var_B8 = var_A8
  loc_00409B25: var_98 = Me.Height
  loc_00409B2D: var_BC = var_98
  loc_00409B76: If global_0040D000 = 0 Then
  loc_00409B80: Else
  loc_00409B8B: End If
  loc_00409B98: If global_0040D000 = 0 Then
  loc_00409BA2: Else
  loc_00409BAD: End If
  loc_00409BAF: var_6C = ((var_98 / 15) + (var_9C / 15))
  loc_00409BC9: var_FC = eax+0000006Ch
  loc_00409BDC: If global_0040D000 = 0 Then
  loc_00409BE6: Else
  loc_00409BF1: End If
  loc_00409BFE: If global_0040D000 = 0 Then
  loc_00409C08: Else
  loc_00409C13: End If
  loc_00409C1F: var_800C = CDbl(((var_A0 / 15) + (var_A4 / 15)))
  loc_00409C3C: GoTo loc_00409C48
  loc_00409C50: var_7C = var_100
  loc_00409C64: var_108 = edx+0000006Ch
  loc_00409C77: If global_0040D000 = 0 Then
  loc_00409C81: Else
  loc_00409C8C: End If
  loc_00409C96: var_8010 = CDbl((var_A8 / 15))
  loc_00409CB3: GoTo loc_00409CBF
  loc_00409CC7: var_8C = var_10C
  loc_00409CEA: var_34 = global_64.Y
  loc_00409D5A: If CBool((var_34 > var_6C) Or var_100 Or var_10C) Then
  loc_00409D77:   var_98 = var_34.Height
  loc_00409D7F:   var_AC = var_98
  loc_00409DE4:   var_34.Top = ((0 - var_98) + 50)
  loc_00409E22: End If
  loc_00409E39: var_98 = var_34.Left
  loc_00409E3E: var_AC = var_98
  loc_00409E87: var_9C = var_34.Left
  loc_00409E8C: var_B0 = var_9C
  loc_00409ED5: var_A0 = var_34.Width
  loc_00409EDD: var_B4 = var_A0
  loc_00409F1F: var_128 = eax+0000006Ch
  loc_00409F32: If global_0040D000 = 0 Then
  loc_00409F3C: Else
  loc_00409F47: End If
  loc_00409F51: var_801C = CDbl((var_98 / 15))
  loc_00409F6E: GoTo loc_00409F7A
  loc_00409F80: var_134 = ecx+0000006Ch
  loc_00409F93: If global_0040D000 = 0 Then
  loc_00409F9D: Else
  loc_00409FA8: End If
  loc_00409FB5: If global_0040D000 = 0 Then
  loc_00409FBF: Else
  loc_00409FCA: End If
  loc_00409FD6: var_8020 = CDbl(((var_9C / 15) + (var_A0 / 15)))
  loc_00409FF3: GoTo loc_00409FFF
  loc_0040A012: var_7C = (0 And var_138)
  loc_0040A047: var_34 = global_64.Y
  loc_0040A097: If CBool((0 And var_138) And (var_34 < 3)) Then
  loc_0040A0E9: End If
  loc_0040A105: var_AC = var_34.Left
  loc_0040A16C: var_98 = var_34.Height
  loc_0040A174: var_AC = var_98
  loc_0040A1C0: var_9C = var_34.Top
  loc_0040A1C5: var_B0 = var_9C
  loc_0040A20E: var_A0 = var_34.Top
  loc_0040A213: var_B4 = var_A0
  loc_0040A25C: var_A4 = var_34.Width
  loc_0040A264: var_B8 = var_A4
  loc_0040A2B0: var_A8 = var_34.Left
  loc_0040A2B5: var_BC = var_A8
  loc_0040A2F4: var_15C = eax+00000070h
  loc_0040A307: If global_0040D000 = 0 Then
  loc_0040A311: Else
  loc_0040A31C: End If
  loc_0040A329: If global_0040D000 = 0 Then
  loc_0040A333: Else
  loc_0040A33E: End If
  loc_0040A34A: var_8030 = CDbl(((var_98 / 15) + (var_9C / 15)))
  loc_0040A367: GoTo loc_0040A373
  loc_0040A379: var_168 = ecx+00000070h
  loc_0040A38C: If global_0040D000 = 0 Then
  loc_0040A396: Else
  loc_0040A3A1: End If
  loc_0040A3AB: var_8034 = CDbl((var_A0 / 15))
  loc_0040A3C8: GoTo loc_0040A3D4
  loc_0040A3DA: var_174 = edx+0000006Ch
  loc_0040A3ED: If global_0040D000 = 0 Then
  loc_0040A3F7: Else
  loc_0040A402: End If
  loc_0040A40F: If global_0040D000 = 0 Then
  loc_0040A419: Else
  loc_0040A424: End If
  loc_0040A430: var_8038 = CDbl(((var_A4 / 15) + (var_A8 / 15)))
  loc_0040A44D: GoTo loc_0040A459
  loc_0040A47C: If ((0 Or var_16C) Or 0) Then
  loc_0040A499:   var_98 = var_34.Width
  loc_0040A4A1:   var_AC = var_98
  loc_0040A506:   var_34.Left = ((0 - var_98) + 50)
  loc_0040A544: End If
  loc_0040A55B: var_98 = var_34.Top
  loc_0040A560: var_AC = var_98
  loc_0040A5A9: var_9C = var_34.Height
  loc_0040A5B1: var_B0 = var_9C
  loc_0040A5FD: var_A0 = var_34.Top
  loc_0040A602: var_B4 = var_A0
  loc_0040A641: var_194 = eax+00000070h
  loc_0040A654: If global_0040D000 = 0 Then
  loc_0040A65E: Else
  loc_0040A669: End If
  loc_0040A673: var_803C = CDbl((var_98 / 15))
  loc_0040A690: GoTo loc_0040A69C
  loc_0040A6A2: var_1A0 = ecx+00000070h
  loc_0040A6B5: If global_0040D000 = 0 Then
  loc_0040A6BF: Else
  loc_0040A6CA: End If
  loc_0040A6D7: If global_0040D000 = 0 Then
  loc_0040A6E1: Else
  loc_0040A6EC: End If
  loc_0040A6F8: var_8040 = CDbl(((var_9C / 15) + (var_A0 / 15)))
  loc_0040A715: GoTo loc_0040A721
  loc_0040A74A: If ((0 And (global_108 < 3)) And 0) Then
  loc_0040A763:   var_AC = Me
  loc_0040A79C: End If
  loc_0040A7DA: var_AC = var_1AC
  loc_0040A7F3: var_24 = Global.Screen
  loc_0040A7F8: var_B0 = var_24
  loc_0040A837: var_B4 = var_24
  loc_0040A853: var_9C = var_B4.Width
  loc_0040A85B: var_B8 = var_9C
  loc_0040A8AA: var_A0 = var_B4.Width
  loc_0040A8B2: var_BC = var_A0
  loc_0040A903: var_C0 = var_B4.Left
  loc_0040A952: var_8048 = CSng((var_9C - var_A0))
  loc_0040A96F: GoTo loc_0040A97B
  loc_0040A99C: If 0 Then
  loc_0040A9B9:   var_98 = var_B4.Height
  loc_0040A9C1:   var_AC = var_98
  loc_0040AA0D:   var_9C = var_B4.Top
  loc_0040AA12:   var_B0 = var_9C
  loc_0040AA5B:   var_A0 = var_B4.Top
  loc_0040AAA9:   var_A4 = var_A0.Left
  loc_0040AAAE:   var_B8 = var_A4
  loc_0040AAED:   var_1D8 = eax+00000070h
  loc_0040AB00:   If global_0040D000 = 0 Then
  loc_0040AB0A:   Else
  loc_0040AB15:   End If
  loc_0040AB22:   If global_0040D000 = 0 Then
  loc_0040AB2C:   Else
  loc_0040AB37:   End If
  loc_0040AB43:   var_804C = CDbl(((var_98 / 15) + (var_9C / 15)))
  loc_0040AB60:   GoTo loc_0040AB6C
  loc_0040AB72:   var_1E4 = ecx+00000070h
  loc_0040AB85:   If global_0040D000 = 0 Then
  loc_0040AB8F:   Else
  loc_0040AB9A:   End If
  loc_0040ABA4:   var_8050 = CDbl((var_A0 / 15))
  loc_0040ABC1:   GoTo loc_0040ABCD
  loc_0040ABD3:   var_1F0 = edx+0000006Ch
  loc_0040ABE6:   If global_0040D000 = 0 Then
  loc_0040ABF0:   Else
  loc_0040ABFB:   End If
  loc_0040AC05:   var_8054 = CDbl((var_A4 / 15))
  loc_0040AC22:   GoTo loc_0040AC2E
  loc_0040AC51:   If ((0 Or var_1E8) Or 0) Then
  loc_0040AC95:     var_AC = var_1F8
  loc_0040ACAE:     var_24 = Global.Screen
  loc_0040ACB3:     var_B0 = var_24
  loc_0040ACF2:     var_B4 = var_24
  loc_0040AD0E:     var_98 = var_B4.Width
  loc_0040AD16:     var_B8 = var_98
  loc_0040AD78:     var_B4.Left = (var_98 - 50)
  loc_0040ADBF:   End If
  loc_0040ADFD:   var_AC = var_208
  loc_0040AE16:   var_24 = Global.Screen
  loc_0040AE1B:   var_B0 = var_24
  loc_0040AE5A:   var_B4 = var_24
  loc_0040AE76:   var_98 = var_B4.Width
  loc_0040AE7E:   var_B8 = var_98
  loc_0040AECD:   var_9C = var_B4.Top
  loc_0040AED2:   var_BC = var_9C
  loc_0040AF1B:   var_A0 = var_B4.Height
  loc_0040AF23:   var_C0 = var_A0
  loc_0040AF6F:   var_A4 = var_B4.Top
  loc_0040AF74:   var_C4 = var_A4
  loc_0040AFB3:   var_224 = eax+0000006Ch
  loc_0040AFC6:   If global_0040D000 = 0 Then
  loc_0040AFD0:   Else
  loc_0040AFDB:   End If
  loc_0040AFEB:   var_8060 = CDbl(((var_98 / 15) - 3))
  loc_0040B008:   GoTo loc_0040B014
  loc_0040B01A:   var_230 = ecx+00000070h
  loc_0040B02D:   If global_0040D000 = 0 Then
  loc_0040B037:   Else
  loc_0040B042:   End If
  loc_0040B04C:   var_8064 = CDbl((var_9C / 15))
  loc_0040B069:   GoTo loc_0040B075
  loc_0040B07B:   var_23C = edx+00000070h
  loc_0040B08E:   If global_0040D000 = 0 Then
  loc_0040B098:   Else
  loc_0040B0A3:   End If
  loc_0040B0B0:   If global_0040D000 = 0 Then
  loc_0040B0BA:   Else
  loc_0040B0C5:   End If
  loc_0040B0D1:   var_8068 = CDbl(((var_A0 / 15) + (var_A4 / 15)))
  loc_0040B0EE:   GoTo loc_0040B0FA
  loc_0040B131:   If ((0 And var_234) And 0) Then
  loc_0040B14E:     var_9C = var_B4.Width
  loc_0040B156:     var_AC = var_9C
  loc_0040B1C9:     var_B0 = var_248
  loc_0040B1E2:     var_24 = Global.Screen
  loc_0040B1E7:     var_B4 = var_24
  loc_0040B226:     var_B8 = var_24
  loc_0040B242:     var_98 = var_B8.Width
  loc_0040B24A:     var_BC = var_98
  loc_0040B2AC:     var_B8.Left = (var_98 - var_9C)
  loc_0040B2F3:   End If
  loc_0040B2F3: End If
  loc_0040B300: GoTo loc_0040B327
  loc_0040B326: Exit Sub
  loc_0040B327: ' Referenced from: 0040B300
End Sub

Private Sub Command1_Click() '408140
  Dim var_20 As Variant
  Dim var_24 As form1.Label1
  Dim var_54 As Label
  Dim var_8030 As Timer
  loc_004081E3: If (form1.Timer1.Enabled = True) Then
  loc_00408200:   form1.Timer1.Enabled = False
  loc_00408228:   If global_104 Then
  loc_0040823B:     Select Case Me
  loc_00408242:       Case 1
  loc_00408252:         var_54 = form1.Label1
  loc_00408296:         If Form2.Combo1.Text < 0 Then
  loc_0040829C:           GoTo loc_00408494
  loc_004082A1:         Case 2
  loc_004082EB:           var_1C = Form2.Combo2.Text
  loc_00408313:           form1.Label1.Caption = var_1C
  loc_0040831A:           If var_1C < 0 Then
  loc_00408320:             GoTo loc_0040853D
  loc_00408325:           Case 3
  loc_00408335:             var_54 = form1.Label1
  loc_0040835F:             GoTo loc_0040827C
  loc_00408364:           Case 4
  loc_00408374:             var_54 = form1.Label1
  loc_0040839E:             GoTo loc_00408419
  loc_004083A0:           Case 5
  loc_004083B0:             var_54 = form1.Label1
  loc_004083DA:             GoTo loc_0040827C
  loc_004083DF:           Case 6
  loc_004083EF:             var_54 = form1.Label1
  loc_00408419:             ' Referenced from: 0040839E
  loc_00408433:             If Form2.Combo6.Text >= 0 Then GoTo loc_00408309
  loc_00408439:             GoTo loc_004082F7
  loc_0040843E:           Case 7
  loc_0040844E:             var_54 = form1.Label1
  loc_00408492:             If Form2.Combo7.Text < 0 Then
  loc_00408494:               ' Referenced from: 0040829C
  loc_004084A0:               var_1C = CheckObj(Form2.Combo7, global_00405918, 168)
  loc_004084A6:             End If
  loc_004084A6:           End If
  loc_004084B0:           var_54.Caption = var_1C
  loc_004084B7:           If var_54 < 0 Then
  loc_004084BD:             GoTo loc_004085DD
  loc_004084C2:           Case 8
  loc_0040850C:             var_1C = Form2.Combo8.Text
  loc_00408534:             form1.Label1.Caption = var_1C
  loc_0040853B:             If var_1C < 0 Then
  loc_0040853D:               ' Referenced from: 00408320
  loc_00408546:               var_1C = CheckObj(form1.Label1, global_00405928, 84)
  loc_0040854C:             End If
  loc_0040854C:           End If
  loc_0040855D:           GoTo loc_004085FD
  loc_00408562:         Case 9
  loc_00408570:           Set var_24 = form1.Label1
  loc_00408572:           var_54 = var_24
  loc_004085D4:           var_54.Caption = Form2.Combo9.Text
  loc_004085DB:           If var_54 < 0 Then
  loc_004085DD:             ' Referenced from: 004084BD
  loc_004085E6:             var_54 = CheckObj(var_54, global_00405928, 84)
  loc_004085EC:           End If
  loc_004085EC:         End If
  loc_004085FD:         ' Referenced from: 0040855D
  loc_00408608:       End If
  loc_00408608:   End Select
  loc_00408621:   var_1C = form1.Label1.Caption
  loc_00408655:   GoTo loc_00408659
  loc_00408672:   If eax Then
  loc_0040868E:     form1.Label2.Caption = "运气不好，重来！"
  loc_004086AF:   End If
  loc_004086CA:   global_60 = FreeFile(10)
  loc_004086E1:   Open global_100 For Input As #global_60 Len = -1
  loc_004086EC:   var_802C = EOF(global_60)
  loc_004086F5:   If var_802C = 0 Then
  loc_00408704:     Line Input #global_60, global_56
  loc_00408738:     var_1C = form1.Label1.Caption
  loc_0040875E:     var_70 = var_18(1)
  loc_00408776:     GoTo loc_0040877A
  loc_00408791:     If edi = 0 Then GoTo loc_004086E7
  loc_004087A5:     Set var_20 = form1.Label2
  loc_004087B3:     var_20.Caption = global_56
  loc_004087D4:     GoTo loc_004086E7
  loc_004087D9:   End If
  loc_004087DE:   Close #global_60
  loc_004087E6: Else
  loc_004087F4:   call var_8030 = var_20(var_20, form1.Timer1, var_20, var_24, Me, 0, 0, 0)
  loc_004087FD:   Timer1.Enabled = True
  loc_0040881E: End If
  loc_0040882B: GoTo loc_00408853
  loc_00408852: Exit Sub
  loc_00408853: ' Referenced from: 0040882B
End Sub

Private Sub Command1_KeyPress(KeyAscii As Integer) '4088A0
  Dim global_0040D038 As Form
  loc_00408901: If KeyAscii = 112 Then
  loc_0040891D:   global_64 = global_00405954
  loc_00408933:   global_80 = global_0040595C
  loc_0040893A: Else
  loc_0040893E:   If global_80 = 108 Then
  loc_00408998:     If CBool((global_64 = global_00405954) And (global_80 = global_0040595C)) Then
  loc_004089AD:       global_80 = global_00405964
  loc_004089BD:     Else
  loc_004089D0:       global_64 = global_0040595C
  loc_004089E0:     Else
  loc_004089E4:       If global_64 = 115 Then
  loc_00408A3B:         If CBool((global_80 = global_00405964) And (global_64 = global_00405954)) Then
  loc_00408AB1:           var_8028 = Form2.Show 1, var_58
  loc_00408AE6:           global_64 = global_0040595C
  loc_00408AF0:         Else
  loc_00408B03:           global_0040D038 = global_0040595C
  loc_00408B0D:         Else
  loc_00408B21:           global_64 = global_0040595C
  loc_00408B27:         End If
  loc_00408B27:       End If
  loc_00408B27:     End If
  loc_00408B27:   End If
  loc_00408B27: End If
  loc_00408B2E: If KeyAscii = 48 Then
  loc_00408B34: End If
  loc_00408B38: If KeyAscii = 49 Then
  loc_00408BC9:   If (Form2.Combo1.Text = global_0040595C) Then
  loc_00408BCE:     global_104 = 1
  loc_00408BD6:   Else
  loc_00408BD9:     global_104 = 0
  loc_00408BE1:   Else
  loc_00408BED:   End If
  loc_00408BED: End If
  loc_00408BF4: If KeyAscii = 50 Then
  loc_00408C79:   If (Form2.Combo2.Text = global_0040595C) Then
  loc_00408C7E:     global_104 = 2
  loc_00408C86:   Else
  loc_00408C89:     global_104 = 0
  loc_00408C8F:   End If
  loc_00408C8F: End If
  loc_00408C96: If KeyAscii = 51 Then
  loc_00408D1B:   If (Form2.Combo3.Text = global_0040595C) Then
  loc_00408D20:     global_104 = 3
  loc_00408D28:   Else
  loc_00408D2B:     global_104 = 0
  loc_00408D31:   End If
  loc_00408D31: End If
  loc_00408D38: If KeyAscii = 52 Then
  loc_00408DBD:   If (Form2.Combo4.Text = global_0040595C) Then
  loc_00408DC2:     global_104 = 4
  loc_00408DCA:   Else
  loc_00408DCD:     global_104 = 0
  loc_00408DD3:   End If
  loc_00408DD3: End If
  loc_00408DDA: If KeyAscii = 53 Then
  loc_00408E5F:   If (Form2.Combo5.Text = global_0040595C) Then
  loc_00408E64:     global_104 = 5
  loc_00408E6C:   Else
  loc_00408E6F:     global_104 = 0
  loc_00408E75:   End If
  loc_00408E75: End If
  loc_00408E7C: If KeyAscii = 54 Then
  loc_00408F01:   If (Form2.Combo6.Text = global_0040595C) Then
  loc_00408F06:     global_104 = 6
  loc_00408F0E:   Else
  loc_00408F11:     global_104 = 0
  loc_00408F17:   End If
  loc_00408F17: End If
  loc_00408F1E: If KeyAscii = 55 Then
  loc_00408FA3:   If (Form2.Combo7.Text = global_0040595C) Then
  loc_00408FA8:     global_104 = 7
  loc_00408FB0:   Else
  loc_00408FB3:     global_104 = 0
  loc_00408FB9:   End If
  loc_00408FB9: End If
  loc_00408FC0: If KeyAscii = 56 Then
  loc_00409045:   If (Form2.Combo8.Text = global_0040595C) Then
  loc_0040904A:     global_104 = 8
  loc_00409052:   Else
  loc_00409055:     global_104 = 0
  loc_0040905B:   End If
  loc_0040905B: End If
  loc_00409062: If KeyAscii = 57 Then
  loc_004090E7:   If (Form2.Combo9.Text = global_0040595C) Then
  loc_004090EC:     global_104 = 9
  loc_004090F4:   Else
  loc_004090F7:     global_104 = 0
  loc_004090FD:   End If
  loc_004090FD: End If
  loc_00409109: GoTo loc_00409135
  loc_00409134: Exit Sub
  loc_00409135: ' Referenced from: 00409109
End Sub

Private Sub changetitle_Click() '408050
  loc_004080F1: var_8008 = Dialog.Show 2, var_20
End Sub

Private Sub Timer1_Timer() '409670
  loc_00409725: form1.Label1.Caption = CStr(Int((Rnd(10) * global_52)))
  loc_00409775: global_60 = FreeFile(10)
  loc_00409788: Open global_100 For Input As #global_60 Len = -1
  loc_00409793: var_800C = EOF(global_60)
  loc_0040979C: If var_800C = 0 Then
  loc_004097AB:   Line Input #global_60, global_56
  loc_004097CE:   var_1C = form1.Label1.Caption
  loc_004097F4:   var_68 = var_18
  loc_0040980C:   GoTo loc_00409810
  loc_00409827:   If edi Then
  loc_00409845:     form1.Label2.Caption = global_56
  loc_00409866:   End If
  loc_00409870:   var_18 = var_18(1)
  loc_00409873:   GoTo loc_0040978E
  loc_00409878: End If
  loc_0040987D: Close #global_60
  loc_00409890: GoTo loc_004098AE
  loc_004098AD: Exit Sub
  loc_004098AE: ' Referenced from: 00409890
End Sub

Private Sub Form_Load() '409160
  loc_004091D8: form1.Caption = "云南省文山县 penglaoshi 设计制作"
  loc_00409225: var_8008 = SetWindowPos(form1.hWnd, -1, 0, 0, 0, 0, 3)
  loc_0040924B: form1.Timer2.Enabled = True
  loc_0040927A: Randomize(10)
  loc_00409341: form1.Timer1.Enabled = False
  loc_0040937D: global_60 = FreeFile(10)
  loc_00409393: Open Global.App.EXEName & ".txt" For Input As #global_60 Len = -1
  loc_004093AA: var_801C = EOF(global_60)
  loc_004093B4: If var_801C = 0 Then
  loc_004093BA:   Line Input #global_60, global_56
  loc_004093C0:   global_52 = global_52 + 1
  loc_004093C6:   global_52 = global_52+1
  loc_004093CA:   GoTo loc_004093A5
  loc_004093CC: End If
  loc_004093CC: Close #Me
  loc_004093DE: GoTo loc_00409406
  loc_00409405: Exit Sub
  loc_00409406: ' Referenced from: 004093DE
End Sub

Private Sub Form_MouseUp(Button As Integer, Shift As Integer, X As Single, Y As Single) '409430
  loc_0040948B: If Button = 2 Then
  loc_004094D2:   var_34 = X
  loc_00409566:   form1.file.PopupMenu form1.file, 2, var_28, form1.file, var_20
  loc_00409599: End If
  loc_004095A2: GoTo loc_004095B8
  loc_004095B7: Exit Sub
  loc_004095B8: ' Referenced from: 004095A2
End Sub

Private Sub homepage_Click() '4095E0
  loc_00409628: var_8004 = form1.OpenSite("http://hi.baidu.com/penglaoshi")
End Sub

Public Sub OpenSite(sURL) '407F30
  loc_00407FA1: Set var_1C = CreateObject("InternetExplorer.Application", 0)
  loc_00407FD5: var_1C.Navigate(sURL)
  loc_00407FFC: var_1C.Visible = True
  loc_0040800F: GoTo loc_0040801B
  loc_0040801A: Exit Sub
  loc_0040801B: ' Referenced from: 0040800F
End Sub
