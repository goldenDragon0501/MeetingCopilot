# Real-call validation

AIVoice Copilot is **not production-ready** until it has been checked in real calls on the computer you will use.
The automated tests and benchmarks ran on a development VPS that has no meeting apps, no microphone and no GPU. This
guide is the checklist for doing that.

**Cost:** none. Use free accounts of the meeting apps and a second device you already have.

## 1. Prepare (once, about 15 minutes)

1. **Measure the computer.** Run `tools\hardware-benchmark\Run-Benchmark.cmd`. Keep the report: it tells you which
   mode to use and what speed to expect.
2. **Set up the app:**
   - choose the recommended mode in Settings → Assistant;
   - fill in your profile;
   - in Settings → Audio, choose *Application* capture.
3. **Set up the test call:**
   - **Customer:** a friend or colleague, or your own second device (phone or laptop) logged in to a second account.
   - **Consent:** tell the person the call is a test and that the assistant transcribes it.
   - **Sound:** the customer side must use a separate device. If it is on the same PC, its sound is captured twice.
4. **Timing:** keep a stopwatch app open on your phone. If you want a recording, recording your own screen with
   Windows' Snipping Tool (Win+Shift+R) also works.

## 2. Test matrix

Test each meeting app you use, at least once in each language you need.

| # | Meeting app | Call type | Language | Done |
|---|---|---|---|---|
| 1 | Zoom | Video | English | ☐ |
| 2 | Microsoft Teams | Video | English | ☐ |
| 3 | Google Meet (Chrome/Edge) | Video | English | ☐ |
| 4 | Discord | Voice | English | ☐ |
| 5 | Telegram Desktop | Voice | Portuguese | ☐ |
| 6 | WhatsApp Desktop | Voice | Spanish | ☐ |
| 7 | Workana (in the browser) | Video | Portuguese or Spanish | ☐ |

For each call:

1. Link the meeting window (*Link window*).
2. Pick the app's process in Settings → Audio.
3. Start the AI session.
4. Ask the 10 questions below.

## 3. Questions to ask (the "customer" reads these)

Read them naturally, at normal speed, with a short pause between sentences.

**English**

1. Hi, thanks for joining. Could you tell me a bit about your experience with web applications?
2. We have an online store on Shopify and the checkout fails for customers in Brazil. Can you fix that?
3. How long would it take you to build a simple admin dashboard for our orders?
4. Our current system is an old PHP app. Would you rewrite it or improve what we have?
5. What would you charge for something like this, roughly?
6. We also need it hosted somewhere reliable. Can you take care of that?
7. Have you worked with payment integrations like Stripe or PayPal before?
8. The last developer disappeared halfway through. How do you keep clients updated?
9. Can you start next week, and how many hours a week could you give us?
10. Great. What do you need from us to get started?

**Portuguese:**

1. Oi, obrigado por entrar. Pode me contar um pouco da sua experiência com aplicações web?
2. Temos uma loja no Shopify e o checkout falha para clientes no Brasil. Você consegue resolver?
3. Quanto tempo levaria para criar um painel administrativo simples para os pedidos?
4. Nosso sistema atual é um app antigo em PHP. Você reescreveria ou melhoraria o que temos?
5. Quanto você cobraria por algo assim, mais ou menos?

**Spanish:**

1. Hola, gracias por conectarte. ¿Me cuentas un poco de tu experiencia con aplicaciones web?
2. Tenemos una tienda en Shopify y el pago falla para clientes en Brasil. ¿Puedes arreglarlo?
3. ¿Cuánto tardarías en hacer un panel de administración sencillo para los pedidos?
4. Nuestro sistema actual es una app vieja en PHP. ¿La reescribirías o mejorarías lo que tenemos?
5. ¿Cuánto cobrarías por algo así, más o menos?

## 4. What to record for each question

Press **F8** about one second after the customer stops talking, the way you would in a real call.

| Measure | How | Target |
|---|---|---|
| **A. Transcript complete** | Did the transcript show the customer's last words before you pressed F8? | yes |
| **B. First words** | Stopwatch from F8 until the first words appear in *Final response* | under 1 s |
| **C. Complete answer** | Stopwatch from F8 until the answer and both questions are complete | under 3 s |
| **D. Right answer** | Does it answer what was asked, in the customer's language, without inventing facts? | yes |
| **E. Two questions** | Exactly two follow-up questions, complete, not cut off | yes |
| **F. Not outdated** | Does it answer the latest question, not an earlier one? | yes |
| **G. No duplicates** | Does each sentence appear only once in the transcript? | yes |
| **H. Video** | Is the customer's video visible and smooth in the left panel? | yes |
| **I. Your call** | Was the call itself unaffected (no audio dropouts, no lag)? | yes |

When the call ends, also write down the footer values: **F8 … ms** (median time to show a prepared answer) and
**TTFT … ms** (median time to the first generated word), and the CPU %.

### Results sheet

Copy this into a spreadsheet, one row per question:

```
app,language,question,transcript_complete,first_words_s,complete_s,right_answer,two_questions,not_outdated,no_duplicates,notes
Zoom,en,1,yes,1.8,6.5,yes,yes,yes,yes,
```

## 5. Pass criteria

The version can be called production-ready **for the tested apps and languages** when:

- **every answer:**
  - is correct (D),
  - has two complete questions (E),
  - is up to date (F),
  - and the call itself is unaffected (I);
- **for at least 9 of 10 questions,** the transcript was complete at F8 (A), with no duplicates (G);
- **the median of B is under 1 s and the median of C is under 3 s.** If not, the result is "works, but slower than
  the target on this computer". Note the hardware report next to it.

A failure in D, E, F or I is a bug. Report it with the app, the language, the question and the notes.

## 6. Privacy reminders

- Audio never leaves the computer.
- Transcripts are stored only if *Save transcripts* is enabled in Settings → Privacy, and can be deleted there.
- Always tell participants that an assistant is transcribing the call.
