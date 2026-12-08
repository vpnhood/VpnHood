# Bumps the monorepo's version by its bump.yml and waits for the bump's commit on develop, for the release scripts
# (pub/Client, pub/Connect and pub/Server PublishByGithub.ps1). It returns that commit, which the app's publish then builds: a branch
# name would build whatever develop holds when each job checks out, and a rerun of a failed job later still.
#
# The wait is for the commit, "Publish v<version>" by the bump, not for a run id: GitHub's run list can lag behind a
# dispatch or leave a new run out, and the newest listed run was then an old one, already finished, so the app's
# publish went out before its bump. A run of bump.yml that started after the dispatch and failed stops the wait.
function Invoke-GithubBump {
    param(
        [Parameter(Mandatory = $true)] [string]$monoRepo,
        [Parameter(Mandatory = $true)] [bool]$prerelease,
        [int]$timeoutMinutes = 20
    )

    $start = [DateTime]::UtcNow.AddSeconds(-5);
    Write-Host "Dispatching bump on $monoRepo ..." -ForegroundColor Cyan;
    gh workflow run bump.yml --repo $monoRepo --ref develop `
        -f "prerelease=$($prerelease.ToString().ToLower())" `
        -f "then_publish_nugets=false";
    if ($LASTEXITCODE -ne 0) { throw "Failed to dispatch bump.yml on $monoRepo."; }

    $since = $start.ToString("yyyy-MM-ddTHH:mm:ssZ");
    $deadline = [DateTime]::UtcNow.AddMinutes($timeoutMinutes);
    while ([DateTime]::UtcNow -lt $deadline) {
        Start-Sleep -Seconds 15;
        $commits = gh api "repos/$monoRepo/commits?sha=develop&since=$since&per_page=30" `
            --jq '.[] | select(.commit.message | startswith("Publish v")) | [.sha, (.commit.message | split("\n")[0])] | @tsv';
        if ($LASTEXITCODE -eq 0 -and $commits) {
            $sha, $subject = (@($commits)[0] -split "`t", 2);
            $version = $subject.Substring("Publish v".Length).Trim();
            $pub = Get-GithubPubVersion -monoRepo $monoRepo -sha $sha;
            if ("$($pub.Prerelease)" -ne "$prerelease") {
                throw "The bump made $version with Prerelease=$($pub.Prerelease), where a $(if ($prerelease) { 'prerelease' } else { 'release' }) was asked for.";
            }
            Write-Host "Bumped to $version ($sha)." -ForegroundColor Green;
            return [pscustomobject]@{ Sha = $sha; Version = $version };
        }

        $failed = gh run list --repo $monoRepo --workflow bump.yml -L 10 --json databaseId,createdAt,conclusion `
            --jq "[.[] | select(.createdAt >= `"$since`" and (.conclusion == `"failure`" or .conclusion == `"cancelled`"))] | .[0].databaseId";
        if ($LASTEXITCODE -eq 0 -and $failed -and $failed -ne "null") {
            throw "The bump run $failed failed; nothing was published. Fix the bump, then retry.";
        }
        Write-Host "  waiting for the bump's commit on develop ..." -ForegroundColor DarkGray;
    }
    throw "No bump commit reached develop within $timeoutMinutes minutes; check bump.yml's runs. Nothing was published.";
}

# The monorepo's pub/PubVersion.json at a commit, as GitHub has it.
function Get-GithubPubVersion {
    param(
        [Parameter(Mandatory = $true)] [string]$monoRepo,
        [Parameter(Mandatory = $true)] [string]$sha
    )

    $content = gh api "repos/$monoRepo/contents/pub/PubVersion.json?ref=$sha" --jq '.content';
    if ($LASTEXITCODE -ne 0) { throw "Could not read pub/PubVersion.json at $sha of $monoRepo."; }
    return [System.Text.Encoding]::UTF8.GetString([Convert]::FromBase64String((@($content) -join ""))) | ConvertFrom-Json;
}
