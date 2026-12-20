"""The wheel carries the native library, so it is platform specific (metadata is in pyproject.toml)."""
from setuptools import setup
from setuptools.dist import Distribution


class BinaryDistribution(Distribution):
    def has_ext_modules(self):
        return True


try:
    from wheel.bdist_wheel import bdist_wheel as _bdist_wheel

    class bdist_wheel(_bdist_wheel):
        def finalize_options(self):
            super().finalize_options()
            self.root_is_pure = False

        def get_tag(self):
            _python, _abi, plat = super().get_tag()
            return "py3", "none", plat               # ctypes only: one wheel per platform, any Python 3

    cmdclass = {"bdist_wheel": bdist_wheel}
except ImportError:
    cmdclass = {}

setup(distclass=BinaryDistribution, cmdclass=cmdclass)
