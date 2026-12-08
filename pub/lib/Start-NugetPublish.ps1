# A stable release publishes the NuGet libraries at the version it bumped to, so nuget.org carries what the code and
# developer.vpnhood.com (built from develop) show: 9.1.888 and 9.1.890 went out without them, and the site's API
# reference named members no package had. A prerelease publishes none: NuGet carries only stable versions
# (RELEASE-STRATEGY.md). publish_nugets.yml skips its job outside the vpnhood org, so a fork's release pushes nothing.
function Start-NugetPublish {
    param(
        [Parameter(Mandatory = $true)] [string]$monoRepo,
        [Parameter(Mandatory = $true)] [string]$ref
    )

    Write-Host "Starting the NuGet publish of $ref ..." -ForegroundColor Cyan;
    gh workflow run publish_nugets.yml --repo $monoRepo --ref develop -f "ref=$ref";
    if ($LASTEXITCODE -ne 0) {
        Write-Warning "The NuGet publish did not start; start it with ref=$ref at https://github.com/$monoRepo/actions/workflows/publish_nugets.yml";
    }
}
