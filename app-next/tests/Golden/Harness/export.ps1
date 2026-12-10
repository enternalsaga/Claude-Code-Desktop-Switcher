# The harness's own round trip (tests\Core\HarnessTests.cs): a tiny function with the kinds of value an export can produce.
# Windows PowerShell reads a script without a BOM as ANSI, so non-ASCII text is built from char codes.
function Get-HarnessSample {
    $title = [string][char]0x0110 + [char]0x1EC1 + ' ' + [char]0x00E1 + 'n "A" <b> & ' + "'c' \ d"
    return [ordered]@{
        text = $title
        count = 3
        size = 5000000000
        ratio = 0.5
        yes = $true
        nothing = $null
        one = @('only')
        none = @()
        rows = @(
            [ordered]@{ name = 'a'; at = '2026-12-10T04:22:24Z' }
            [ordered]@{ name = 'b'; at = [DateTimeOffset]::FromUnixTimeSeconds(0).UtcDateTime.ToString('yyyy-MM-ddTHH:mm:ssZ') }
        )
    }
}

return [ordered]@{ sample = (Get-HarnessSample) }
