{ pkgs, ... }:

{
  languages.dotnet = {
    enable = true;
    version = "10.0";
    lsp.enable = false;
  };

  packages = with pkgs; [
    _7zz
    git
    jq
    python3
    ripgrep
  ];

  env.DOTNET_CLI_TELEMETRY_OPTOUT = "1";
  env.DOTNET_NOLOGO = "1";

  # Smoke test for the dev shell, not a build of the WinUI solution.
  enterTest = ''
    case "$(dotnet --version)" in
      10.0.*) ;;
      *) echo "Expected the .NET 10 SDK" >&2; exit 1 ;;
    esac
    git --version
    jq --version
    python3 --version
    rg --version
  '';
}
