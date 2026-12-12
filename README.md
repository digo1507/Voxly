# Voxly

Aplicación de Windows para escribir texto, convertirlo con voces locales de Windows, voces neuronales Edge TTS o Fish Audio y enviar el audio a una salida seleccionable. Las voces locales suelen generar más rápido; los motores en línea requieren internet. Para usarlo como micrófono en una llamada se necesita un cable de audio virtual, por ejemplo [VB-CABLE](https://vb-audio.com/Cable/).

## Preparación

1. Instala VB-CABLE desde su sitio oficial y reinicia Windows si el instalador lo solicita.
2. Ejecuta `publish\win-x64-conversation-runtime\Voxly.exe`. Conserva juntos los archivos de esa carpeta; es una publicación autónoma y no requiere instalar .NET. También está disponible `publish\win-x64\Voxly.exe`. Si VB-CABLE no está instalado, Voxly avisa al abrirse y desactiva el envío al micrófono.
3. También puedes abrir `TextToMic.csproj` en Visual Studio con el desarrollo de escritorio de .NET, o ejecutar desde esta carpeta:

   ```powershell
   dotnet run
   ```

4. En **Control de voz**, primero elige `Voces rápidas · Windows`, `Fish Audio` u `Otras voces · Edge Neural`; después elige una voz de esa categoría. Para Fish Audio, crea una clave con alcance `tts:write` en [API Keys de Fish Audio](https://fish.audio/app/api-keys/), pega la clave y el `reference_id` y pulsa **Guardar esta voz**. Puedes asignarle un nombre; Voxly guarda la voz y, si Fish Audio la proporciona, muestra su imagen. Las voces guardadas quedan en tu PC. La clave y los ajustes de Fish se cifran con DPAPI en tu usuario de Windows. El panel de control se puede desplazar para acceder a las opciones inferiores.
5. En Zoom, Discord u otra llamada, selecciona `CABLE Output (VB-Audio Virtual Cable)` como micrófono.
6. Pulsa una frase rápida para insertarla en el mensaje. **＋ Agregar** guarda la selección actual o, si no hay selección, el texto completo como otra frase rápida.
7. Para añadir un efecto, escribe una etiqueta como `#risa` y pulsa **Agregar sonido** para asociarle un archivo WAV o MP3. La etiqueta aparecerá como un botón para insertarla; usa ▶ para previsualizar y × para quitar el clip.
8. Pulsa **Enviar al micrófono** o Enter para hablar; usa Ctrl+Enter para insertar un salto de línea. Los textos largos empiezan a reproducirse por fragmentos mientras se prepara lo siguiente. **Detener** corta la reproducción.
9. Las frases rápidas añadidas con **＋ Agregar** permanecen guardadas al cerrar Voxly. Los fragmentos de voz ya generados se guardan en caché local por texto y configuración de voz; al repetirlos, Voxly reutiliza el audio sin volver a llamar al servicio.
10. Para usar el **asistente conversacional local**, instala Ollama y descarga un modelo, por ejemplo `ollama pull qwen2.5:3b`. Deja Ollama ejecutándose, activa **Asistente conversacional**, elige el dispositivo donde escuchas la llamada y escribe el contexto de esa llamada. Voxly descargará Whisper Base (~150 MB) la primera vez, transcribirá localmente y responderá usando la voz seleccionada en **Control de voz**. Windows procesa la voz localmente; Fish Audio y Edge Neural requieren internet y pueden usar sus cuotas. La llamada continúa sonando normalmente. El audio de la llamada, el contexto y el historial no se envían ni guardan; si eliges Fish o Edge, el texto de la respuesta se envía al proveedor elegido para generar la voz.

La lista de voces Edge TTS está integrada en la aplicación; para generarlas se requiere conexión a internet y el texto se envía a Microsoft. La integración usa un servicio en línea comunitario, no una API oficial de Microsoft, así que su disponibilidad puede cambiar. Los efectos de sonido permanecen en los archivos que selecciones en tu PC.
