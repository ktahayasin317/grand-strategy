# Fetch the Natural Earth GeoJSON files the map generator needs.
# Public domain data: https://www.naturalearthdata.com/
$ErrorActionPreference = 'Stop'
$dst = Join-Path $PSScriptRoot 'geodata'
New-Item -ItemType Directory -Force -Path $dst | Out-Null
$base = 'https://raw.githubusercontent.com/nvkelso/natural-earth-vector/master/geojson/'
$files = @(
    'ne_10m_admin_1_states_provinces.geojson',
    'ne_10m_admin_0_countries.geojson',
    'ne_10m_land.geojson',
    'ne_10m_lakes.geojson',
    'ne_10m_geography_regions_polys.geojson',
    'ne_10m_glaciated_areas.geojson'
)
foreach ($file in $files) {
    $out = Join-Path $dst $file
    if (Test-Path $out) {
        Write-Host "have  $file"
        continue
    }
    Write-Host "fetch $file ..."
    Invoke-WebRequest -Uri ($base + $file) -OutFile $out -UseBasicParsing
}
Write-Host "geodata ready in $dst"
