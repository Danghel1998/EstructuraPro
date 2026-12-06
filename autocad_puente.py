"""
EstructuraPro · dibujo en AutoCAD en tiempo real (API COM de AutoCAD).

Recibe una lista de entidades en metros (líneas, polilíneas, barras, textos y cotas) y las dibuja
en el dibujo activo de AutoCAD. Cada elemento (viga, columna, zapata…) ocupa su propio lugar en el
espacio modelo: si se vuelve a enviar el mismo elemento, se borra lo anterior y se dibuja de nuevo.
"""
import array
import time

_ACAD = {"app": None, "doc": None, "grupos": {}, "x": 0.0}
SEP = 2.0  # separación entre elementos (m)


def _pt(x, y, z=0.0):
    return array.array("d", [float(x), float(y), float(z)])


def _reintentar(fn, *a):
    """AutoCAD rechaza llamadas mientras está ocupado (RPC_E_CALL_REJECTED): reintenta un momento."""
    for i in range(40):
        try:
            return fn(*a)
        except Exception as e:  # noqa: BLE001
            if "rechaz" in str(e).lower() or "-2147418111" in str(e) or "0x80010001" in str(e).lower():
                time.sleep(0.15)
                continue
            raise
    return fn(*a)


def _conectar(nuevo=False):
    try:
        import comtypes
        comtypes.CoInitialize()
    except Exception:  # noqa: BLE001
        pass
    import comtypes.client as cc
    app = _ACAD["app"]
    try:
        if app is not None:
            app.Visible  # noqa: B018  ¿sigue viva la conexión?
    except Exception:  # noqa: BLE001
        app = None
    if app is None:
        try:
            app = cc.GetActiveObject("AutoCAD.Application", dynamic=True)
        except OSError:
            app = cc.CreateObject("AutoCAD.Application", dynamic=True)
            time.sleep(3)
        app.Visible = True
        _ACAD.update(app=app, doc=None, grupos={}, x=0.0)
    doc = _ACAD["doc"]
    try:
        if doc is not None:
            doc.Name  # noqa: B018
    except Exception:  # noqa: BLE001
        doc = None
    if nuevo or doc is None:
        doc = _reintentar(lambda: app.Documents.Add()) if (nuevo or app.Documents.Count == 0) else app.ActiveDocument
        _ACAD.update(doc=doc, grupos={}, x=0.0)
    return app, doc


def _capa(doc, nombre, spec):
    """spec = color ACI, o [color, tipo de línea, grosor en centésimas de mm]"""
    color, ltype, lw = (spec + [None, None])[:3] if isinstance(spec, list) else (spec, None, None)
    try:
        capa = doc.Layers.Item(nombre)
    except Exception:  # noqa: BLE001
        capa = doc.Layers.Add(nombre)
    try:
        capa.color = int(color)
    except Exception:  # noqa: BLE001
        pass
    if ltype and ltype.lower() != "continuous":
        try:
            doc.Linetypes.Item(ltype)
        except Exception:  # noqa: BLE001
            for f in ("acad.lin", "acadiso.lin"):
                try:
                    doc.Linetypes.Load(ltype, f)
                    break
                except Exception:  # noqa: BLE001
                    pass
        try:
            capa.Linetype = ltype
        except Exception:  # noqa: BLE001
            pass
    if lw:
        try:
            capa.Lineweight = int(lw)
        except Exception:  # noqa: BLE001
            pass


ESTILO = "EST-ROMANS"


def _preparar(doc):
    """estilo de texto romans.shx y escala de líneas para un dibujo en metros a 1/50"""
    try:
        try:
            st = doc.TextStyles.Item(ESTILO)
        except Exception:  # noqa: BLE001
            st = doc.TextStyles.Add(ESTILO)
            st.fontFile = "romans.shx"
            st.Width = 0.85
        doc.ActiveTextStyle = st
    except Exception:  # noqa: BLE001
        pass
    try:
        doc.SetVariable("LTSCALE", 0.25)
        doc.SetVariable("LWDISPLAY", 1)
    except Exception:  # noqa: BLE001
        pass


def _texto(ms, e, ox, oy):
    t = ms.AddText(str(e["s"]), _pt(ox + e["p"][0], oy + e["p"][1]), float(e.get("h", 0.05)))
    try:
        t.StyleName = ESTILO
    except Exception:  # noqa: BLE001
        pass
    al = e.get("al", "l")
    if al in ("c", "r", "m"):
        t.Alignment = {"c": 1, "r": 2, "m": 10}[al]  # acAlignmentCenter / Right / MiddleCenter
        t.TextAlignmentPoint = _pt(ox + e["p"][0], oy + e["p"][1])
    if e.get("rot"):
        t.Rotation = float(e["rot"])
    return t


def _entidad(ms, e, ox, oy):
    t = e["t"]
    if t == "l":
        return ms.AddLine(_pt(ox + e["a"][0], oy + e["a"][1]), _pt(ox + e["b"][0], oy + e["b"][1]))
    if t == "p":
        pts = array.array("d", [v for x, y in e["pts"] for v in (ox + x, oy + y)])
        o = ms.AddLightWeightPolyline(pts)
        if e.get("cerrado"):
            o.Closed = True
        if e.get("w"):
            o.ConstantWidth = float(e["w"])
        return o
    if t == "c":
        return ms.AddCircle(_pt(ox + e["c"][0], oy + e["c"][1]), float(e["r"]))
    if t == "b":  # barra en corte: círculo relleno (dona de ancho = radio)
        r = float(e["r"])
        cx, cy = ox + e["c"][0], oy + e["c"][1]
        o = ms.AddLightWeightPolyline(array.array("d", [cx - r / 2, cy, cx + r / 2, cy]))
        o.SetBulge(0, 1.0)
        o.SetBulge(1, 1.0)
        o.Closed = True
        o.ConstantWidth = r
        return o
    if t == "t":
        return _texto(ms, e, ox, oy)
    if t == "d":  # cota alineada
        p = e.get("p") or [(e["a"][0] + e["b"][0]) / 2, (e["a"][1] + e["b"][1]) / 2 + 0.25]
        o = ms.AddDimAligned(_pt(ox + e["a"][0], oy + e["a"][1]), _pt(ox + e["b"][0], oy + e["b"][1]), _pt(ox + p[0], oy + p[1]))
        h = float(e.get("h", 0.05))
        try:
            o.TextHeight = h
            o.ArrowheadSize = h * 0.8
            o.ExtensionLineExtend = h * 0.6
            o.ExtensionLineOffset = h * 0.4
            o.TextGap = h * 0.3
            o.PrimaryUnitsPrecision = 2
            o.Arrowhead1Type = 4  # acArrowArchTick
            o.Arrowhead2Type = 4
            o.TextStyle = ESTILO
            if e.get("txt"):
                o.TextOverride = str(e["txt"])
        except Exception:  # noqa: BLE001
            pass
        return o
    return None


def dibujar(datos):
    """datos = {clave, titulo, capas:{nombre: color | [color, linetype, lineweight]}, ents:[...], ancho, alto, ref, nuevo}"""
    app, doc = _conectar(bool(datos.get("nuevo")))
    ms = doc.ModelSpace
    for n, c in (datos.get("capas") or {}).items():
        _reintentar(_capa, doc, n, c)
    _preparar(doc)
    clave = str(datos.get("clave") or "")
    g = _ACAD["grupos"].get(clave)
    if g:  # redibujo: borra lo anterior del mismo elemento y usa su mismo lugar
        for h in g["h"]:
            try:
                _reintentar(lambda hh=h: doc.HandleToObject(hh).Delete())
            except Exception:  # noqa: BLE001
                pass
        ox, oy = g["o"]
    else:
        ox, oy = _ACAD["x"], 0.0
        _ACAD["x"] += float(datos.get("ancho", 10)) + SEP
    rx, ry = (datos.get("ref") or [0.0, 0.0])[:2]
    ex, ey = ox - float(rx), oy - float(ry)  # la esquina inferior izquierda del plano va al origen de su lugar
    hs, errores = [], 0
    for e in datos.get("ents") or []:
        try:
            o = _reintentar(_entidad, ms, e, ex, ey)
            if o is None:
                continue
            if e.get("L"):
                o.Layer = e["L"]
            hs.append(o.Handle)
        except Exception:  # noqa: BLE001
            errores += 1
    _ACAD["grupos"][clave] = {"h": hs, "o": (ox, oy)}
    try:
        a, h = float(datos.get("ancho", 10)), float(datos.get("alto", 6))
        _reintentar(app.ZoomWindow, _pt(ox - 1, oy - 1), _pt(ox + a + 1, oy + h + 1))
    except Exception:  # noqa: BLE001
        pass
    return {"ok": True, "dibujo": doc.Name, "entidades": len(hs), "errores": errores, "origen": [ox, oy]}
