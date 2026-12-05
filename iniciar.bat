@echo off
title EstructuraPro - puente con ETABS (modo script)
cd /d "%~dp0"
set PY=
py --version >NUL 2>&1 && set PY=py
if not defined PY python --version >NUL 2>&1 && set PY=python
if not defined PY (echo No se encontro Python. Usa EstructuraPro.exe de la seccion Releases. & pause & exit /b)
%PY% -m pip install --quiet --disable-pip-version-check comtypes
%PY% etabs_puente.py
pause
