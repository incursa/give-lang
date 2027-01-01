"""Common descriptive statistics. Samples enter in block order, excluding the discard."""
import math
from statistics import mean, median, stdev


def stats(values):
    samples = list(values)
    if len(samples) != 9 or not all(type(x) in (float, int) and math.isfinite(x) and x > 0 for x in samples):
        raise ValueError("expected nine positive finite observations")
    med = median(samples)
    cv = stdev(samples) / mean(samples)
    return dict(n=len(samples), median=med, min=min(samples), max=max(samples), cv=cv,
                variable=cv > .10 or max(samples) - min(samples) > .25 * med, samples=samples)
