# EstructuraPro

Diseño en concreto armado (E.060) a partir del modelo de ETABS: **zapatas** (motor de ZapatasPro), **vigas de cimentación**, **columnas** (ColumnasPro), **muros / placas**, **vigas** (VigasPro), **losas** y **escaleras**, con memoria de cálculo.

## Programa de escritorio (Windows)

1. Ve a **Releases** (columna derecha) y descarga `EstructuraPro.exe` de la última versión.
2. Ábrelo con doble clic. No hace falta instalar Python ni nada más.
3. Para leer el modelo en vivo: abre ETABS con tu modelo, corre el análisis (F5) y pulsa **Leer de ETABS en vivo**.

La primera vez Windows puede mostrar «Windows protegió su PC»: *Más información → Ejecutar de todas formas* (el programa no tiene firma digital).

## Versión web

https://danghel1998.github.io/EstructuraPro/ — carga el Excel exportado de ETABS (*File → Export → ETABS Tables to Excel*).

## Estructura

- `docs/` — la app (también se publica en GitHub Pages).
- `etabs_puente.py` — puente con ETABS (CSI OAPI vía `comtypes`); `iniciar.bat` lo ejecuta con Python instalado.
- `escritorio/app.py` — ventana de escritorio (pywebview) + puente.
- `.github/workflows/escritorio.yml` — compila `EstructuraPro.exe` en Windows y lo publica en Releases en cada cambio.

El diseño automático es una propuesta que debe revisar un ingeniero.
