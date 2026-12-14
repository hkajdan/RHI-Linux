/* Harmless fixture module: identify a game-local DLL or ASI without modifying any process. */
__declspec(dllexport) int RhiAsiFixtureMarker(void)
{
    return 1;
}
