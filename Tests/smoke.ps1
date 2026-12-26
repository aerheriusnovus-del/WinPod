param([string]$Bin=(Join-Path $PSScriptRoot '../dist'),[int]$IdleSeconds=15,[switch]$WithWindow)
$ErrorActionPreference = 'Stop'
$Bin = (Resolve-Path $Bin).Path
$runId=[Guid]::NewGuid().ToString('N')
$previous=$env:AIRTOSS_TEST_INSTANCE
$env:AIRTOSS_TEST_INSTANCE=$runId
$pipeName='AirToss.v1.'+[Security.Principal.WindowsIdentity]::GetCurrent().User.Value+'.'+(Get-Process -Id $PID).SessionId+'.'+$runId
function Request($command) {
    $pipe=[IO.Pipes.NamedPipeClientStream]::new('.',$pipeName,[IO.Pipes.PipeDirection]::InOut)
    try {
        $pipe.Connect(6000)
        $out=[IO.StreamWriter]::new($pipe,[Text.UTF8Encoding]::new($false),1024,$true)
        $out.WriteLine(($command|ConvertTo-Json -Compress)); $out.Flush()
        $reader=[IO.StreamReader]::new($pipe)
        $reply=$reader.ReadLineAsync()
        if(!$reply.Wait(12000)){throw 'IPC reply timeout'}
        return ($reply.Result | ConvertFrom-Json)
    } finally {$pipe.Dispose()}
}
function Ok($command) {
    $reply=Request $command
    if($reply.Error){throw $reply.Error}
    $reply.State
}
function Assert($condition,$message) {if(!$condition){throw $message}}
$app=Start-Process (Join-Path $Bin 'AirToss.exe') '--tray' -PassThru -WindowStyle Hidden
try {
    $state=Ok @{Action='state'}
    Assert (!$state.Active -and $state.Latency -eq 240) 'Expected an idle host at 240 ms'
    # A connected client that has not sent its request must not block the window.
    $slow=[IO.Pipes.NamedPipeClientStream]::new('.',$pipeName,[IO.Pipes.PipeDirection]::InOut)
    try{
        $slow.Connect(3000)
        $fast=[Diagnostics.Stopwatch]::StartNew()
        Assert ((Ok @{Action='state'}).Status -eq '未连接') 'Status unavailable while another client is connected'
        Assert ($fast.ElapsedMilliseconds -lt 3000) 'Foreground state waited for a slow client'
    }finally{$slow.Dispose()}
    $app.Refresh(); $cpu=$app.TotalProcessorTime.TotalSeconds
    $watch=[Diagnostics.Stopwatch]::StartNew()
    Start-Sleep -Seconds $IdleSeconds
    $app.Refresh()
    $result=[ordered]@{IdleSeconds=$watch.Elapsed.TotalSeconds;CpuSeconds=$app.TotalProcessorTime.TotalSeconds-$cpu;PrivateMiB=[Math]::Round($app.PrivateMemorySize64/1MB,1);WorkingSetMiB=[Math]::Round($app.WorkingSet64/1MB,1);DevicesFound=(Ok @{Action='state'}).Devices.Count;HotkeyRegistered=$state.HotkeyReady}
    foreach($ms in 120,180,240,300,200,173) {
        Ok @{Action='latency';Value=$ms}
        Assert ((Ok @{Action='state'}).Latency -eq $ms) 'Preset/custom save failed'
    }
    Assert ((Request @{Action='latency';Value=2001}).Error) 'Invalid latency was accepted'
    Ok @{Action='manual';Id='测试音箱';Text='192.0.2.1';Value=7000}
    Assert ((Ok @{Action='state'}).Devices.Id -contains 'manual:192.0.2.1:7000') 'Manual device missing'
    Ok @{Action='forget';Id='manual:192.0.2.1:7000'}
    Ok @{Action='hotkey';Text=''}
    Assert ((Ok @{Action='state'}).Hotkey -eq '') 'Hotkey disable failed'
    Ok @{Action='hotkey';Id='window';Text='6:122'}
    Assert ((Ok @{Action='state'}).WindowHotkey -eq '6:122') 'Window shortcut was not saved'
    Assert ((Request @{Action='hotkey';Text='6:122'}).Error) 'Conflicting global shortcut was accepted'
    $mixer=(Request @{Action='studio'}).Studio
    Assert ($mixer.Outputs.Count -gt 0) 'Studio could not enumerate outputs'
    Ok @{Action='options';Text='48000';Value=2}
    $state=Ok @{Action='state'}
    Assert ($state.Rate -eq '48000' -and !$state.Reconnect -and $state.Standby) 'Settings did not persist'
    Ok @{Action='mark'}
    Assert ((Ok @{Action='state';Value=1}).Events.Kind -contains '标记') 'Missing timeline marker'
    Assert ((Request @{Action='volume';Value=30}).Error) 'Idle volume incorrectly reported success'
    if($WithWindow) {
        # Seed appearance only inside this run's isolated profile. A manual receiver makes the UI test work offline.
        Ok @{Action='manual';Id='000 AirToss QA';Text='192.0.2.2';Value=7000}
        $alias='AirToss 测试音箱'
        $devicePreferences=@{}
        foreach($device in (Ok @{Action='state'}).Devices){$devicePreferences[$device.Id]=@{Name=$alias;Finish='blue'}}
        $profileDirectory=Join-Path ([IO.Path]::GetTempPath()) ('AirToss-tests/'+$runId)
        $appearance=@{Mode='dark';CustomAccent=$true;Accent='#723CAB';Devices=$devicePreferences}
        $appearance | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath (Join-Path $profileDirectory 'appearance.json') -Encoding utf8
        Ok @{Action='open'}
        $until=[DateTime]::UtcNow.AddSeconds(20)
        do {
            $front=Get-CimInstance Win32_Process -Filter "ParentProcessId=$($app.Id) AND Name='AirToss.Window.exe'" | Select-Object -First 1
            if($front){$ui=Get-Process -Id $front.ProcessId -ErrorAction SilentlyContinue}
            if($ui -and $ui.MainWindowHandle -ne 0){break}
            Start-Sleep -Milliseconds 250
        } while([DateTime]::UtcNow -lt $until)
        Assert ($ui -and $ui.MainWindowHandle -ne 0) 'WinUI window did not appear'
        Add-Type -AssemblyName UIAutomationClient,UIAutomationTypes
        $root=[Windows.Automation.AutomationElement]::FromHandle($ui.MainWindowHandle)
        $scope=[Windows.Automation.TreeScope]::Descendants
        function Element($id) {
            $condition=[Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::AutomationIdProperty,$id)
            $root.FindFirst($scope,$condition)
        }
        function ByName($parent,$name) {
            $filter=[Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::NameProperty,$name)
            $parent.FindFirst($scope,$filter)
        }
        function WaitFor([scriptblock]$condition,[string]$message) {
            $end=[DateTime]::UtcNow.AddSeconds(8)
            do {
                if(& $condition){return}
                Start-Sleep -Milliseconds 100
            } while([DateTime]::UtcNow -lt $end)
            throw $message
        }
        WaitFor { (Element 'Status').Current.Name -eq '未连接' } 'Window did not consume the host state'
        WaitFor { (Element 'PlayingName').Current.Name -eq $alias } 'Device display name was not restored'
        $range=(Element 'LatencySlider').GetCurrentPattern([Windows.Automation.RangeValuePattern]::Pattern)
        Assert ($range.Current.Minimum -eq 0 -and $range.Current.Maximum -eq 2000) 'Incorrect latency slider range'
        $range.SetValue(183)
        WaitFor { (Ok @{Action='state'}).Latency -eq 183 } 'Custom latency from slider did not reach the host'
        $preset=ByName $root '180 ms'
        Assert ($null -ne $preset) '180 ms preset is missing'
        $toggle=$preset.GetCurrentPattern([Windows.Automation.TogglePattern]::Pattern)
        $toggle.Toggle()
        WaitFor { (Ok @{Action='state'}).Latency -eq 180 -and $range.Current.Value -eq 180 } 'Preset and latency slider disagree'

        function CheckPlaybackBounds([bool]$sideBySide) {
            $viewport=(Element 'DetailScroll').Current.BoundingRectangle
            $edit=(Element 'EditSpeaker').Current.BoundingRectangle
            $name=(Element 'PlayingName').Current.BoundingRectangle
            $speakers=(Element 'Speakers').Current.BoundingRectangle
            $connect=(Element 'ConnectButton').Current.BoundingRectangle
            $volume=(Element 'Volume').Current.BoundingRectangle
            $slider=(Element 'LatencySlider').Current.BoundingRectangle
            $field=(Element 'LatencyNumber').Current.BoundingRectangle
            $recent=(Element 'Recent').Current.BoundingRectangle
            Assert (!$edit.IsEmpty -and !$speakers.IsEmpty -and !$connect.IsEmpty -and !$volume.IsEmpty -and !$slider.IsEmpty -and !$field.IsEmpty -and !$recent.IsEmpty) 'Speaker details or console controls are clipped'
            foreach($rect in @($name,$edit,$speakers,$connect,$volume,$slider,$field,$recent)){
                Assert ($rect.Left -ge $viewport.Left-1 -and $rect.Right -le $viewport.Right+1) 'Playback detail outside the horizontal viewport'
            }
            Assert ($edit.Bottom -le $volume.Top+1 -and $connect.Bottom -le $volume.Top+1) 'Hero banner overlaps control panel'
            Assert ($volume.Bottom -le $field.Top+1 -and $volume.Bottom -le $slider.Top+1 -and $field.Right -le $slider.Left+1) 'Volume row overlaps latency row or latency slider is not placed beside latency input'
            Assert ($slider.Bottom -le $recent.Top+1) 'Control panel overlaps companion cards'
            if($sideBySide){
                $liveLat=(Element 'LiveLatencyValue').Current.BoundingRectangle
                Assert (!$liveLat.IsEmpty -and $recent.Right -le $liveLat.Left+1) 'Companion cards are not side-by-side'
                Assert ($edit.Right -le $connect.Left+1) 'Hero banner is not horizontal'
                Assert ($name.Top -le ($viewport.Top + $viewport.Height * 0.25)) 'Top hero banner left excessive empty top space'
                Assert ($recent.Bottom -ge ($viewport.Top + $viewport.Height * 0.62)) 'Playback layout left excessive empty bottom space'
            }
        }
        $windowPattern=$root.GetCurrentPattern([Windows.Automation.WindowPattern]::Pattern)
        $transform=$root.GetCurrentPattern([Windows.Automation.TransformPattern]::Pattern)
        $normal=$root.Current.BoundingRectangle
        $windowPattern.SetWindowVisualState([Windows.Automation.WindowVisualState]::Maximized)
        Start-Sleep -Milliseconds 450
        CheckPlaybackBounds $true
        Assert (((Element 'Recent').Current.Name -split '\r?\n').Count -eq 3) 'Maximized playback should show three recent events' 
        $windowPattern.SetWindowVisualState([Windows.Automation.WindowVisualState]::Normal)
        Start-Sleep -Milliseconds 250
        $transform.Resize(590,[Math]::Max($normal.Height,760))
        Start-Sleep -Milliseconds 350
        CheckPlaybackBounds $false
        $transform.Resize($normal.Width,$normal.Height)
        Start-Sleep -Milliseconds 250
        Assert (((Element 'Recent').Current.Name -split '\r?\n').Count -eq 1) 'Restored playback should show one recent event'
        $result.ResponsiveLayoutVerified=$true

        function SelectPage($page){
            $item=ByName (Element 'Navigation') $page
            if($null -eq $item){$item=ByName (Element 'SettingsNavigation') $page}
            Assert ($null -ne $item) "Missing navigation item: $page"
            $item.GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern).Select()
            WaitFor { (Element 'PageTitle').Current.Name -eq $page } "Could not navigate to $page"
        }
        function SelectSettingsTab($tab){
            $button=ByName $root $tab
            Assert ($null -ne $button) "Missing settings tab: $tab"
            $button.GetCurrentPattern([Windows.Automation.TogglePattern]::Pattern).Toggle()
        }
        Assert ((Element 'Navigation').GetCurrentPattern([Windows.Automation.SelectionPattern]::Pattern).Current.GetSelection().Count -eq 1) 'Navigation unavailable after cold start'
        Assert ($null -ne (Element 'Speakers')) 'Speaker picker missing from playback page'
        foreach($removed in '设备','声音路由','个性化','场景','声音校准'){
            Assert ($null -eq (ByName (Element 'Navigation') $removed) -and $null -eq (ByName (Element 'SettingsNavigation') $removed)) "Removed navigation item: $removed"
        }
        SelectPage '混音台'
        WaitFor { $null -ne (Element 'AppList') -and $null -ne (Element 'EqHint') -and $null -ne (Element 'ManualMix') -and $null -ne (Element 'LiveMix') } 'Mixer page controls missing'
        SelectPage '运行记录'
        WaitFor { $null -ne (Element 'LogMark') -and $null -ne (Element 'StatLocalValue') -and $null -ne (Element 'EventCountLabel') -and $null -ne (Element 'Timeline') } 'Logs page controls missing'
        SelectPage '设置'
        SelectSettingsTab '音频'
        WaitFor { $null -ne (Element 'CableList') } 'Audio settings tab did not open'
        SelectSettingsTab '场景'
        WaitFor { $null -ne (Element 'IdleDisconnect') } 'Automation settings tab did not open'
        SelectSettingsTab '外观'
        WaitFor { $null -ne (Element 'AppearanceMode') } 'Appearance settings tab did not open'
        $mode=(Element 'AppearanceMode').GetCurrentPattern([Windows.Automation.SelectionPattern]::Pattern)
        Assert ($mode.Current.GetSelection()[0].Current.Name -eq '深色') 'Saved theme did not load'
        foreach($wanted in '浅色','深色','跟随系统','深色','浅色','深色'){
            $combo=Element 'AppearanceMode'
            $combo.GetCurrentPattern([Windows.Automation.ExpandCollapsePattern]::Pattern).Expand()
            WaitFor { $null -ne (ByName $combo $wanted) } "Missing theme choice $wanted"
            (ByName $combo $wanted).GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern).Select()
            $expand=$combo.GetCurrentPattern([Windows.Automation.ExpandCollapsePattern]::Pattern)
            if($expand.Current.ExpandCollapseState -eq 'Expanded'){$expand.Collapse()}
            Start-Sleep -Milliseconds 350
            $expected=@{'浅色'='light';'深色'='dark';'跟随系统'='system'}[$wanted]
            Assert ((Get-Content -Raw (Join-Path $profileDirectory 'appearance.json')|ConvertFrom-Json).Mode -eq $expected) 'Theme did not persist'
            WaitFor { $mode.Current.GetSelection()[0].Current.Name -eq $wanted -and !$ui.HasExited -and $ui.Responding } "Window failed to switch to $wanted"
        }
        Assert ($null -eq (Element 'PageSearch')) 'Removed search box still visible'
        $result.LiveThemeSwitches=6
        Assert ($null -ne (Element 'PickAccent')) 'Custom accent picker is missing'
        (Element 'CrumbParent').GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
        WaitFor { (Element 'PageTitle').Current.Name -eq '播放' } 'Breadcrumb did not return to playback'
        $result.AppearanceAndAliasVerified=$true

        if(!('AirTossMoveTest' -as [type])){
            Add-Type -TypeDefinition 'using System;using System.Runtime.InteropServices;public static class AirTossMoveTest{[DllImport("user32.dll")]public static extern IntPtr SendMessage(IntPtr h,uint m,IntPtr w,IntPtr l);}'
        }
        $null=[AirTossMoveTest]::SendMessage($ui.MainWindowHandle,0x231,0,0)
        try {
            foreach($device in (Ok @{Action='state'}).Devices){Ok @{Action='latency';Id=$device.Id;Value=120}}
            Start-Sleep -Milliseconds 1100
            Assert ($range.Current.Value -eq 180) 'UI continued refreshing during native move'
        } finally {$null=[AirTossMoveTest]::SendMessage($ui.MainWindowHandle,0x232,0,0)}
        WaitFor { $range.Current.Value -eq 120 } 'UI failed to refresh latency after native move'
        $result.NavigationAndMovePauseVerified=$true
        $result.WindowControlsVerified=$true
        $result.WindowTitle=$ui.MainWindowTitle
        $result.WindowPrivateMiB=[Math]::Round($ui.PrivateMemorySize64/1MB,1)
        Assert ($ui.CloseMainWindow()) 'Cannot close WinUI window'
        Assert ($ui.WaitForExit(6000)) 'UI process remained after closing'
        Assert (!(Ok @{Action='state'}).Active) 'Host unavailable after closing window'
    }
    $result | ConvertTo-Json
} finally {
    try {if(!$app.HasExited){$null=Request @{Action='exit'};if(!$app.WaitForExit(8000)){throw 'Host shutdown timeout'}}}
    finally {$env:AIRTOSS_TEST_INSTANCE=$previous}
}
