"""Start the bundled app on a local-only port and open the workbench."""

import os
import sys
import webbrowser
from pathlib import Path

os.environ.setdefault(
    "PACKING_DB",
    str(Path(os.environ["LOCALAPPDATA"]) / "TuichePacking" / "packing.sqlite3"),
)

from app import app  # noqa: E402
from werkzeug.serving import make_server  # noqa: E402

if sys.argv[1:] == ["--self-test"]:
    # Exercise frozen imports, the local database, the UI and the packaged static assets.
    with app.test_client() as client:
        for route in ("/", "/style.css", "/console.js", "/api/tasks"):
            assert client.get(route).status_code == 200, route
    print("Desktop self-test passed.")
else:
    with make_server("127.0.0.1", 0, app, threaded=True) as server:
        url = f"http://127.0.0.1:{server.server_port}/"
        print(f"Packing Console: {url}", flush=True)
        print("Keep this window open while working. Press Ctrl+C to exit.", flush=True)
        webbrowser.open(url)
        server.serve_forever()
