{ lib, pkgs, ... }:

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

  # Avalonia and the NuGet SkiaSharp binaries load these at runtime. On NixOS
  # adding them to PATH is not enough for the native dynamic loader.
  enterShell = lib.optionalString pkgs.stdenv.hostPlatform.isLinux ''
    export LD_LIBRARY_PATH="${lib.makeLibraryPath (with pkgs; [
      fontconfig
      libglvnd
      libice
      libsm
      libx11
      libxcursor
      libxext
      libxi
      libxrandr
    ])}''${LD_LIBRARY_PATH:+:$LD_LIBRARY_PATH}"
  '';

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
