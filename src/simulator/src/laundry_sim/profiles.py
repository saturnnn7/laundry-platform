"""Constants for the simulated machines: cycle steps and typical readings.

Keys are plain strings equal to the values of the Kind and Step enums in
machine.py, so this module has no imports.
"""

# Share of the program minutes spent in each step, in order. Each kind sums to 1.
STEP_SHARES: dict[str, tuple[tuple[str, float], ...]] = {
    "washer": (("fill", 0.10), ("wash", 0.45), ("rinse", 0.25), ("spin", 0.20)),
    "dryer": (("heat", 0.20), ("dry", 0.65), ("cool", 0.15)),
}

# Mean readings as (vibration index, current in A, temperature in C).
STEP_MEANS: dict[str, tuple[float, float, float]] = {
    "fill": (0.3, 0.8, 20.0),
    "wash": (1.0, 2.5, 40.0),
    "rinse": (1.2, 2.0, 30.0),
    "spin": (3.2, 3.0, 28.0),
    "heat": (0.4, 8.0, 65.0),
    "dry": (0.5, 7.0, 60.0),
    "cool": (0.3, 0.8, 40.0),
}

# Readings outside a running cycle.
IDLE_MEANS: tuple[float, float, float] = (0.0, 0.05, 20.0)
FINISHED_MEANS: tuple[float, float, float] = (0.0, 0.05, 20.0)
FAULT_MEANS: tuple[float, float, float] = (0.0, 0.0, 20.0)

# Gaussian noise: sigma as a fraction of the mean.
NOISE_SIGMA_FRACTION = 0.05
