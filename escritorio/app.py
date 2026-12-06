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
os.environ.setdefault("WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS", "--ignore-gpu-blocklist --enable-unsafe-swiftshader")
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


def main():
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
