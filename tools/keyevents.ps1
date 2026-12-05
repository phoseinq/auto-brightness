# Prints the new brightness (0-100) each time the user changes it with the Fn keys or the Windows slider.
# Read by autobright.py (one line per WMI event). Retries until WMI is ready (boot / sign-in screen).
while ($true) {
  try { Register-CimIndicationEvent -Namespace root/WMI -ClassName WmiMonitorBrightnessEvent -SourceIdentifier br -ErrorAction Stop; break }
  catch { Start-Sleep -Seconds 1 }
}
while ($true) {
  $e = Wait-Event -SourceIdentifier br
  [Console]::Out.WriteLine([int]$e.SourceEventArgs.NewEvent.Brightness)
  [Console]::Out.Flush()
  Remove-Event -EventIdentifier $e.EventIdentifier
}
