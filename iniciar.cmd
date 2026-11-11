@echo off
rem Arranca o Orchestrator e abre-o no browser. Fechar esta janela pára o servidor
rem (os terminais do browser terminam e retomam-se depois; as janelas externas continuam).
cd /d "%~dp0"
title Orchestrator
node src\main.ts --open
pause
