# Voxly

Aplicación de Windows para escribir texto, convertirlo con voces locales de Windows o voces neuronales Edge TTS y enviar el audio a una salida seleccionable. Las voces locales suelen generar más rápido; Edge TTS requiere internet y envía el texto a los servicios en línea de Microsoft. Para usarlo como micrófono en una llamada se necesita un cable de audio virtual, por ejemplo [VB-CABLE](https://vb-audio.com/Cable/).

## Preparación

1. Instala VB-CABLE desde su sitio oficial y reinicia Windows si el instalador lo solicita.
2. Ejecuta `publish\win-x64\Voxly.exe`. Es una publicación autónoma; no requiere instalar .NET. Si VB-CABLE no está instalado, Voxly avisa al abrirse y desactiva el envío al micrófono.
3. También puedes abrir `TextToMic.csproj` en Visual Studio con el desarrollo de escritorio de .NET, o ejecutar desde esta carpeta:

   ```powershell
   dotnet run
   ```

4. En la app, elige `Local (rápida)` para usar las voces anteriores de Windows o `Edge Neural` para una voz más natural. Selecciona `CABLE Input` como destino de audio; normalmente queda seleccionado automáticamente. La opción **También escucharlo yo** reproduce el mismo mensaje por tus altavoces/auriculares.
5. En Zoom, Discord u otra llamada, selecciona `CABLE Output (VB-Audio Virtual Cable)` como micrófono.
6. Pulsa una frase rápida para insertarla en el mensaje. **＋ Agregar** guarda la selección actual o, si no hay selección, el texto completo como otra frase rápida.
7. Para añadir un efecto, escribe una etiqueta como `#risa` y pulsa **Agregar sonido** para asociarle un archivo WAV o MP3. La etiqueta aparecerá como un botón para insertarla; usa ▶ para previsualizar y × para quitar el clip.
8. Pulsa **Enviar al micrófono** o Enter para hablar; usa Ctrl+Enter para insertar un salto de línea. Los textos largos empiezan a reproducirse por fragmentos mientras se prepara lo siguiente. **Detener** corta la reproducción.

La lista de voces Edge TTS está integrada en la aplicación; para generarlas se requiere conexión a internet y el texto se envía a Microsoft. La integración usa un servicio en línea comunitario, no una API oficial de Microsoft, así que su disponibilidad puede cambiar. Los efectos de sonido permanecen en los archivos que selecciones en tu PC.
