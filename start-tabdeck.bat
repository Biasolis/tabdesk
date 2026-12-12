@echo off
title TabDeck Server
cd /d "%~dp0"
echo Iniciando TabDeck Server...
dotnet run --no-build
pause
