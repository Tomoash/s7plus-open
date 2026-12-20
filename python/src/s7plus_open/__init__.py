"""s7plus-open: read-only client for S7-1500 / S7-1200 CPUs over S7CommPlus with TLS.

Based on S7CommPlusDriver by Thomas Wiens. LGPL-3.0-or-later.
"""
from ._native import S7PlusError
from .client import DEFAULT_PORT, PlcClient, get_certificate, set_debug, version

__all__ = ["DEFAULT_PORT", "PlcClient", "S7PlusError", "get_certificate", "set_debug", "version"]
__version__ = "0.1.0"
