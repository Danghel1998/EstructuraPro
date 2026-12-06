"""
EstructuraPro · programa de escritorio
Abre la app en una ventana propia y lee el modelo abierto en ETABS (CSI OAPI).
Requisito para leer en vivo: ETABS abierto con el análisis corrido.
"""
import os
import socket
import sys
import tempfile
import threading

sys.path.insert(0, os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
import etabs_puente as ep  # noqa: E402
# WebGL para el modelo 3D aunque la GPU esté en la lista negra del motor (laptops con doble GPU)
os.environ.setdefault("WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS", "--disable-gpu --enable-unsafe-swiftshader")
import webview  # noqa: E402


def puerto():
    s = socket.socket()
    try:
        s.bind(("127.0.0.1", ep.PUERTO))
        return ep.PUERTO  # puerto fijo: la app recuerda tus ajustes entre sesiones
    except OSError:
        return 0  # ya está en uso (otra ventana abierta): toma uno libre
    finally:
        s.close()


ADDIN = """<?xml version="1.0" encoding="utf-8"?>
<RevitAddIns>
  <AddIn Type="Application">
    <Name>EstructuraPro</Name>
    <Assembly>{dll}</Assembly>
    <AddInId>7C1E2B4A-5D3F-4E8A-9B6C-0E2D4F8A1B37</AddInId>
    <FullClassName>EstructuraProRevit.App</FullClassName>
    <VendorId>EPRO</VendorId>
    <VendorDescription>EstructuraPro - Ing. Dan Oliden</VendorDescription>
  </AddIn>
</RevitAddIns>
"""


def instalar_revit():
    """Instala o actualiza el complemento de Revit 2027 (pestaña EstructuraPro) si Revit está instalado."""
    try:
        base = getattr(sys, "_MEIPASS", os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
        src = os.path.join(base, "revit_bin", "EstructuraProRevit.dll")
        appdata = os.environ.get("APPDATA", "")
        if not (os.path.isfile(src) and appdata and os.path.isdir(os.path.join(appdata, "Autodesk", "Revit"))):
            return
        destdir = os.path.join(appdata, "EstructuraPro", "revit2027")
        os.makedirs(destdir, exist_ok=True)
        dest = os.path.join(destdir, "EstructuraProRevit.dll")
        nuevo = open(src, "rb").read()
        if not os.path.isfile(dest) or open(dest, "rb").read() != nuevo:
            try:
                with open(dest, "wb") as f:
                    f.write(nuevo)
            except OSError:
                pass  # Revit abierto con la versión anterior cargada: se actualiza la próxima vez
        addins = os.path.join(appdata, "Autodesk", "Revit", "Addins", "2027")
        os.makedirs(addins, exist_ok=True)
        with open(os.path.join(addins, "EstructuraPro.addin"), "w", encoding="utf-8") as f:
            f.write(ADDIN.format(dll=dest))
    except Exception:  # noqa: BLE001
        pass


def main():
    threading.Thread(target=instalar_revit, daemon=True).start()
    p = puerto()
    srv = ep.HTTPServer(("127.0.0.1", p), ep.Manejador)
    threading.Thread(target=srv.serve_forever, daemon=True).start()
    url = f"http://127.0.0.1:{srv.server_address[1]}/"
    webview.settings["ALLOW_DOWNLOADS"] = True
    webview.create_window("EstructuraPro · Diseño E.060 desde ETABS", url, width=1440, height=920, min_size=(1024, 680))
    if p:
        webview.start(private_mode=False)
    else:  # segunda ventana: perfil propio, si no WebView2 queda en blanco por el perfil bloqueado
        webview.start(private_mode=False, storage_path=tempfile.mkdtemp(prefix="EstructuraPro_"))
    srv.shutdown()


if __name__ == "__main__":
    main()
