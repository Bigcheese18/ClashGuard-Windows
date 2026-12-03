@echo off
rem Re-test questions 1, 2 and 4 only: skips switching the TUN off and on.
"%~dp0wfp-proto.exe" test --rounds 0
