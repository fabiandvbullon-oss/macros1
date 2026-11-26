# Hola Revit en Revit 2025

En Revit, abre **Gestionar → Administrador de macros** y crea o abre un módulo de aplicación en C#. Abre su código y pega esta línea dentro del método que ejecuta la macro `HolaRevit`, conservando la firma que generó Revit.

```csharp
Autodesk.Revit.UI.TaskDialog.Show("Revit", "hola revit");
```

Si el método tiene una instrucción `return`, pega la línea antes de esa instrucción. Guarda y compila el módulo. Luego ejecuta la macro desde el Administrador de macros. El cuadro de diálogo debe mostrar `hola revit`.
