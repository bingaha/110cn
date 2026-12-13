$ErrorActionPreference = 'Stop'
# Restart the cloud gateway (Windows) against the containerized game server.
# Only S9A1_CLOUD_DIRECT_ADDRESS changes (Windows host IP -> WSL IP).
$DirectAddress = ((wsl hostname -I).Split(' ')[0]).Trim()
Write-Output "direct address: $DirectAddress"
$pub = 'G:\DNF110CN\110cn\CloudLauncher\Gateway\publish'
$cert = 'G:\DNF110CN\110cn\Server\runtime\cloud-local\tls\gateway.pfx'
$env:S9A1_MYSQL_RUNTIME_CONNECTION = [Environment]::GetEnvironmentVariable('S9A1_MYSQL_RUNTIME_CONNECTION', 'User')
$env:S9A1_MYSQL_MAINTENANCE_CONNECTION = [Environment]::GetEnvironmentVariable('S9A1_MYSQL_MAINTENANCE_CONNECTION', 'User')
$env:S9A1_CLOUD_DIRECT_ENABLED = 'true'
$env:S9A1_CLOUD_DIRECT_ADDRESS = $DirectAddress
$env:HF100_GATEWAY_CLIENT110 = 'true'
$env:HF100_GATEWAY_CHANNEL_PORT = '7001'
$env:HF100_GATEWAY_GAME_ROOT = 'G:\DNF110CN\110cn\Server'
$env:HF100_GATEWAY_CERTIFICATE = $cert
$env:HF100_GATEWAY_CERTIFICATE_PASSWORD = ((Get-Content -Raw 'G:\DNF110CN\110cn\Server\runtime\cloud-local\cert-password.txt').Trim())
$env:S9A1_CLOUD_TUNNEL_KEY = ((Get-Content -Raw 'G:\DNF110CN\110cn\Server\runtime\cloud-local\tunnel-key.txt').Trim())
Push-Location $pub
& dotnet 'HF100.CloudGateway.dll'
Pop-Location
