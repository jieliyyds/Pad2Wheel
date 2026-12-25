& {
    try { $b=@(Get-Process -ErrorAction Stop | Where-Object { $_.ProcessName -in @('betopgame','aipan70','betopfirmwareext','bootcommander','pad2wheel','g7pro','g7pro.motion') }) }
    catch { Write-Host '无法核实进程状态，请停止检测。'; return }
    if ($b.Count -eq 0) { Write-Host '相关后台均已退出，现在可运行原来的北通 mini v2。'; return }
    $b | Group-Object ProcessName | Select-Object Name,Count | Format-Table -AutoSize
    if (@($b | Where-Object { $_.ProcessName -in @('betopfirmwareext','bootcommander','aipan70') }).Count) {
        Write-Host '存在固件或其他待核实组件。不要强行结束或拔设备，先等待官方操作完成。'
    } else {
        Write-Host '北通窗口右上角 X 会隐藏程序，不等于退出。请确认无升级或设置写入，从原软件的退出入口正常退出；Pad2Wheel也应关闭。'
    }
    Write-Host '本命令仅查看状态，没有关闭任何程序。'
}
