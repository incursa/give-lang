# What must a receiver evaluate?

## Status

Exploring

## Problem

With a valid first field and a division by zero in a spare field, [the current
example](../../examples/receivers/README.md) returns 1 for a field and a free
helper. A method reading that field and a constant-returning method both fail.
The [compatibility tests](../../Experiments/LanguageChecks/ReceiverDemandChecks.cs)
deliberately preserve this behavior.

## Options

Keep complete receiver evaluation, or distinguish validity of the receiver from
the fields its selected operation needs. The second option makes extraction and
member syntax more predictable. It can also remove a formerly visible fault
or provider attempt. Changing existing models silently would be unsafe.

## Questions for architecture

Which predicates must settle before a method can return a constant? Does a
shape or interface dispatch observe extra fields? Which explicit serial or
publication boundaries force completion? Which version admits any changed rule?

## Graduation criteria

Compare field, getter, method and free helper. Put a fault, a held read and a
failed validator in the spare position separately. Repeat through a direct
model, editable source and a pin. Check visible effects, diagnostic locations
and full publication. Include a legacy artifact. See the [receiver model
review](../../Experiments/Computation/LanguageCoverage.md#receiver-validity-and-updates).
