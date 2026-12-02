import laundry_sim
from laundry_sim.cli import main


def test_package_imports():
    assert laundry_sim.__version__ == "0.1.0"


def test_version_flag_prints_version(capsys):
    assert main(["--version"]) == 0
    assert capsys.readouterr().out.strip() == laundry_sim.__version__
