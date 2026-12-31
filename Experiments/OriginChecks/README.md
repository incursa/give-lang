# Debugger origin checks

Run from the repository root with Python 3.9+ and the .NET 10 SDK.

~~~sh
python3 Experiments/OriginChecks/verify.py
~~~

The test copies compiler and host sources into an isolated directory under ignored `tmp/`, builds the BCL and Apps in Release, and drives the compiled debugger through publication and drain. Only the disposable copy of `Core.msf` changes. No third-party Python packages are required.

The brightness sample checks ordinary composition. A second app exercises two calls on one line, three nested calls sharing another line, renamed locals, CRLF and supplementary Unicode. The test aligns tokens in the generated and original files independently of the sidecar, checks every reported frame, and checks exact spans for two representative library expressions.

Changing or removing either original, changing the compiled snapshot, or damaging the metadata must yield generated coordinates alone. Restoring the files and recomposing after an application edit must recover the correct original paths and positions. The token matcher is specific to these fixtures and their integer helper calls.
