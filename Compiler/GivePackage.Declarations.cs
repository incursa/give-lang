// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

namespace Monad.Compiler;

public sealed partial class GivePackage
{
    // The selected entry's effect summary deliberately forgets dormant
    // declarations. A source-only host can impose a narrower admission rule
    // using the actual bound files, including imports of generic templates.
    internal GiveUnit? EditableDeclarations(string path) => editable.GetValueOrDefault(path)?.File;
}
