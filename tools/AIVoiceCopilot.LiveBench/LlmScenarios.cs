namespace AIVoiceCopilot.LiveBench;

/// <summary>
/// 102 representative customer turns (34 English, 34 Portuguese, 34 Spanish). Categories: short questions, long
/// questions, technical terminology, corrections, interruptions (a restart mid-thought), incomplete sentences,
/// budget/timeline, concerns and greetings. Each concept group lists words of which at least one should appear in a
/// relevant answer or follow-up (automatic relevance check; every answer is also written out for human review).
/// </summary>
internal static class LlmScenarios
{
    private static LlmBench.Scenario S(string id, string lang, string cat, string turn, params string[] concepts) =>
        new(id, lang, turn, concepts.Select(c => c.Split('|')).ToArray(), cat);

    public static readonly LlmBench.Scenario[] All =
    {
        // ---------------------------------------------------------------- English (34)
        S("en01", "en", "short", "How much would a simple landing page cost?", "landing|page|site", "cost|price|budget|depend|scope|range"),
        S("en02", "en", "short", "Do you work with React?", "react"),
        S("en03", "en", "short", "Can you start next week?", "week|start|schedule|availab|when"),
        S("en04", "en", "short", "Do you do mobile apps too?", "mobile|app|ios|android"),
        S("en05", "en", "short", "What's your hourly rate?", "rate|hour|price|cost|confirm|depend"),
        S("en06", "en", "greeting", "Hi, can you hear me okay?", "hear|yes|clear|loud|great"),
        S("en07", "en", "long", "We're a mid-size logistics company and right now our dispatchers juggle spreadsheets, phone calls and WhatsApp messages to assign deliveries, which is getting chaotic as we grow. We'd like a single web app where they can see all orders, assign drivers and track status. How would you approach something like that?", "dispatch|driver|order|delivery", "web app|app|system|platform|dashboard"),
        S("en08", "en", "long", "Our online store runs on Shopify and we sell about two thousand orders a month, but inventory lives in a separate warehouse system, and every evening someone exports CSV files to keep stock in sync. It breaks constantly. Could you automate that?", "inventory|stock|sync|warehouse", "shopify|api|integrat|automat"),
        S("en09", "en", "technical", "Our Postgres database slows down badly once a table passes fifty million rows. Would you shard it, or is there something better to try first?", "postgres|database|table", "index|partition|query|explain|replica|cache|vacuum"),
        S("en10", "en", "technical", "Our pods on Kubernetes keep restarting under load. Where would you start looking?", "pod|kubernetes|restart", "memory|limit|log|probe|oom|resource|liveness"),
        S("en11", "en", "technical", "Should we use GraphQL or REST for our new public API?", "graphql|rest|api"),
        S("en12", "en", "technical", "We get a lot of 502 errors from our Nginx load balancer during deploys. Any idea why?", "nginx|502|deploy|load balancer", "health|drain|timeout|upstream|rolling|zero-downtime"),
        S("en13", "en", "technical", "How would you handle authentication for a React Native app with a Node backend?", "auth|login|token|jwt|oauth", "react native|node|backend|app"),
        S("en14", "en", "technical", "Is Redis a good fit for caching our product catalog, or is that overkill?", "redis|cache|caching", "catalog|product"),
        S("en15", "en", "technical", "We want to move our monolith to microservices. Is that a good idea for a team of four developers?", "microservice|monolith", "team|four|developer|small|complex"),
        S("en16", "en", "technical", "Our Docker images are almost two gigabytes. How can we make them smaller?", "docker|image", "multi-stage|alpine|layer|slim|size|smaller"),
        S("en17", "en", "correction", "We need an iOS app. Actually, no, sorry, Android first, most of our drivers use Android phones.", "android"),
        S("en18", "en", "correction", "The budget is around ten thousand, well, maybe closer to fifteen if the scope is right.", "budget|fifteen|15|scope|thousand"),
        S("en19", "en", "correction", "We use MySQL, I mean, we used to, now everything is on Postgres.", "postgres|database"),
        S("en20", "en", "interruption", "So the problem is that our checkout, wait, let me back up. Our payment provider is Stripe and some payments fail silently. Can you look into that?", "stripe|payment|checkout", "log|webhook|error|retry|monitor|investigat"),
        S("en21", "en", "interruption", "We were thinking about, hmm, okay, the real question is whether you can maintain the app after launch.", "maintain|maintenance|support|after launch|ongoing"),
        S("en22", "en", "incomplete", "We need something that can, you know, like, handle the bookings and", "booking|schedul|reservation|calendar"),
        S("en23", "en", "incomplete", "The dashboard should show the sales and the", "dashboard|sales|report|metric"),
        S("en24", "en", "incomplete", "And for the mobile version we were thinking maybe", "mobile|app|version"),
        S("en25", "en", "budget", "Honestly our budget is tight, about five thousand dollars. Is an MVP with a mobile app and an admin panel realistic?", "budget|mvp|scope|feature|priorit|phase", "mobile|admin|app"),
        S("en26", "en", "timeline", "We have an investor demo in six weeks. Could we have something working by then?", "six weeks|demo|weeks|timeline|deadline", "scope|mvp|priorit|core|feature"),
        S("en27", "en", "concern", "The last agency we hired missed every deadline. How do you make sure that doesn't happen again?", "deadline|timeline|schedule|on time", "update|milestone|communicat|demo|transparen|check-in"),
        S("en28", "en", "concern", "We're worried about security, we handle patient data. How would you deal with that?", "security|secure|data|patient", "encrypt|access|complian|hipaa|audit|permission"),
        S("en29", "en", "concern", "What happens if you get sick or disappear in the middle of the project?", "document|handover|code|repository|backup|continuity|access"),
        S("en30", "en", "technical", "Can you integrate our ERP with Salesforce so sales orders flow automatically?", "erp|salesforce", "integrat|api|sync|automat"),
        S("en31", "en", "technical", "We want an AI chatbot that answers customer questions from our documentation. How would that work?", "chatbot|bot|ai|assistant", "documentation|docs|knowledge|retriev|rag|search"),
        S("en32", "en", "short", "Do you sign NDAs?", "nda|confidential|agreement|sign"),
        S("en33", "en", "long", "Right now our support team answers around three hundred emails a day, many are the same questions about delivery times and returns, and we'd like to reduce that load without making customers feel ignored. What would you suggest?", "support|email|question", "automat|faq|chatbot|template|self-service|help center"),
        S("en34", "en", "timeline", "If we started in January, when would the first version be ready?", "january|version|ready|timeline|weeks|scope|depend"),

        // ---------------------------------------------------------------- Portuguese (34)
        S("pt01", "pt", "short", "Quanto custaria um site institucional simples?", "site|institucional|página", "custo|preço|valor|orçamento|depende|escopo"),
        S("pt02", "pt", "short", "Você trabalha com React?", "react"),
        S("pt03", "pt", "short", "Dá para começar semana que vem?", "semana|começar|início|agenda|disponib"),
        S("pt04", "pt", "short", "Você faz aplicativo também?", "aplicativo|app|mobile|celular"),
        S("pt05", "pt", "short", "Qual é o valor da sua hora?", "hora|valor|preço|custo|confirmar|depende"),
        S("pt06", "pt", "greeting", "Oi, tudo bem? Obrigado por arrumar um tempinho pra conversar com a gente.", "obrigad|prazer|tudo|bem|ótimo"),
        S("pt07", "pt", "long", "A gente é uma transportadora de médio porte e hoje os despachantes usam planilha, telefone e WhatsApp pra distribuir as entregas, e isso está virando uma bagunça. Queremos um sistema web onde eles vejam todos os pedidos, escolham o motorista e acompanhem o status. Como você faria isso?", "entrega|motorista|pedido|despach", "sistema|web|aplicativo|plataforma|painel"),
        S("pt08", "pt", "long", "Nossa loja virtual roda na Nuvemshop e o estoque fica num ERP separado. Todo fim de dia alguém exporta planilhas pra atualizar o estoque e sempre dá erro. Dá pra automatizar isso?", "estoque|erp|sincroniz", "integra|api|automat"),
        S("pt09", "pt", "technical", "Nosso banco Postgres fica muito lento quando a tabela passa de cinquenta milhões de linhas. Você faria sharding ou tem algo melhor pra tentar antes?", "postgres|banco|tabela", "índice|indice|particion|consulta|query|réplica|cache"),
        S("pt10", "pt", "technical", "Os pods no Kubernetes ficam reiniciando quando o tráfego aumenta. Por onde você começaria?", "pod|kubernetes|reinici", "memória|memoria|limite|log|probe|recurso"),
        S("pt11", "pt", "technical", "Vale mais a pena usar GraphQL ou REST na nossa API pública nova?", "graphql|rest|api"),
        S("pt12", "pt", "technical", "Como você faria a autenticação de um app em React Native com backend em Node?", "autentica|login|token|jwt|oauth", "react native|node|backend|app"),
        S("pt13", "pt", "technical", "O Redis serve pra fazer cache do catálogo de produtos ou é exagero?", "redis|cache", "catálogo|catalogo|produto"),
        S("pt14", "pt", "technical", "Queremos sair do monolito pra microsserviços. Faz sentido pra um time de quatro devs?", "microsservi|monolito", "time|equipe|quatro|pequen|complex"),
        S("pt15", "pt", "technical", "Precisamos integrar o ERP com a loja virtual pra sincronizar o estoque automaticamente. Você já fez algo parecido?", "erp|estoque|loja", "integra|sincroniz|api"),
        S("pt16", "pt", "technical", "Nossas imagens Docker têm quase dois gigas. Como dá pra diminuir?", "docker|imagem", "multi-stage|alpine|camada|menor|tamanho|slim"),
        S("pt17", "pt", "correction", "Precisamos de um app pra iPhone. Na verdade não, desculpa, Android primeiro, quase todos os motoristas usam Android.", "android"),
        S("pt18", "pt", "correction", "O orçamento é uns dez mil, quer dizer, talvez quinze se o escopo fizer sentido.", "orçamento|quinze|15|escopo|mil"),
        S("pt19", "pt", "correction", "A gente usa MySQL, quer dizer, usava, agora tá tudo no Postgres.", "postgres|banco"),
        S("pt20", "pt", "interruption", "Então, o problema é que o checkout, espera, deixa eu voltar. Nosso gateway de pagamento é o Stripe e alguns pagamentos falham sem aviso. Você consegue investigar?", "stripe|pagamento|checkout", "log|webhook|erro|monitor|investig"),
        S("pt21", "pt", "interruption", "A gente estava pensando em, hmm, tá, a pergunta mesmo é se você consegue dar manutenção depois do lançamento.", "manuten|suporte|lançamento|depois"),
        S("pt22", "pt", "incomplete", "A gente precisa de algo que consiga, tipo, cuidar dos agendamentos e", "agend|reserva|calendário|horário"),
        S("pt23", "pt", "incomplete", "O painel tem que mostrar as vendas e os", "painel|vendas|relatório|indicador|dashboard"),
        S("pt24", "pt", "incomplete", "E pra versão mobile a gente pensou em talvez", "mobile|app|aplicativo|versão"),
        S("pt25", "pt", "budget", "Sendo sincero, nosso orçamento é apertado, uns vinte e cinco mil reais. Dá pra fazer um MVP com app e painel administrativo?", "orçamento|mvp|escopo|prioriz|fase|funcionalidade", "app|painel|aplicativo"),
        S("pt26", "pt", "timeline", "Qual seria o prazo pra primeira versão do aplicativo? A gente queria lançar antes de março.", "prazo|março|semana|entrega|lança", "versão|aplicativo|escopo|funcionalidade"),
        S("pt27", "pt", "concern", "A última agência que contratamos atrasou tudo. Como você garante que isso não vai acontecer?", "prazo|atraso|cronograma|entrega", "atualiza|marco|comunica|demo|transparên|reunião"),
        S("pt28", "pt", "concern", "Nos preocupa muito a segurança dos dados dos pacientes. Como você lidaria com isso?", "segurança|dados|paciente", "criptograf|acesso|lgpd|permiss|auditor|conformidade"),
        S("pt29", "pt", "concern", "E se você ficar doente ou sumir no meio do projeto?", "document|código|repositório|acesso|continuidade|entrega"),
        S("pt30", "pt", "technical", "Dá pra integrar nosso ERP com o Salesforce pra que os pedidos entrem automaticamente?", "erp|salesforce", "integra|api|sincroniz|automát|automat"),
        S("pt31", "pt", "technical", "Queremos um chatbot com IA que responda dúvidas dos clientes usando nossa documentação. Como funcionaria?", "chatbot|bot|ia|assistente", "documenta|base|conhecimento|busca|rag"),
        S("pt32", "pt", "short", "Você assina contrato de confidencialidade?", "confidencial|contrato|nda|assin"),
        S("pt33", "pt", "long", "Hoje nosso time de suporte responde umas trezentas mensagens por dia, a maioria sobre prazo de entrega e troca, e queremos diminuir isso sem o cliente se sentir abandonado. O que você sugere?", "suporte|mensage|cliente", "automat|faq|chatbot|autoatendimento|modelo|central"),
        S("pt34", "pt", "timeline", "Se a gente começasse em janeiro, quando a primeira versão ficaria pronta?", "janeiro|versão|pronta|prazo|semana|escopo|depende"),

        // ---------------------------------------------------------------- Spanish (34)
        S("es01", "es", "short", "¿Cuánto costaría una página web sencilla?", "página|web|sitio", "costo|coste|precio|presupuesto|depende|alcance"),
        S("es02", "es", "short", "¿Trabajas con React?", "react"),
        S("es03", "es", "short", "¿Podrías empezar la semana que viene?", "semana|empezar|inicio|agenda|disponib"),
        S("es04", "es", "short", "¿También haces aplicaciones móviles?", "móvil|movil|app|aplicaci"),
        S("es05", "es", "short", "¿Cuál es tu tarifa por hora?", "tarifa|hora|precio|costo|confirmar|depende"),
        S("es06", "es", "greeting", "Hola, ¿me escuchas bien?", "escucho|sí|claro|perfect|bien"),
        S("es07", "es", "long", "Somos una empresa de logística mediana y ahora mismo los despachadores usan hojas de cálculo, llamadas y WhatsApp para asignar las entregas, y se está volviendo un caos. Queremos una aplicación web donde vean todos los pedidos, asignen conductores y sigan el estado. ¿Cómo lo plantearías?", "entrega|conductor|pedido|despach", "aplicación|web|sistema|plataforma|panel"),
        S("es08", "es", "long", "Nuestra tienda online está en Shopify y el inventario vive en un sistema de almacén aparte. Cada tarde alguien exporta archivos CSV para sincronizar el stock y siempre falla. ¿Se podría automatizar?", "inventario|stock|sincroniz|almacén", "shopify|api|integra|automat"),
        S("es09", "es", "technical", "Nuestra base de datos Postgres se vuelve muy lenta cuando una tabla pasa de cincuenta millones de filas. ¿Harías sharding o hay algo mejor que probar antes?", "postgres|base de datos|tabla", "índice|indice|partici|consulta|query|réplica|caché|cache"),
        S("es10", "es", "technical", "Los pods en Kubernetes se reinician cuando sube la carga. ¿Por dónde empezarías?", "pod|kubernetes|reinici", "memoria|límite|limite|log|probe|recurso"),
        S("es11", "es", "technical", "¿Nos conviene GraphQL o REST para nuestra nueva API pública?", "graphql|rest|api"),
        S("es12", "es", "technical", "¿Cómo manejarías la autenticación de una app en React Native con backend en Node?", "autentica|login|token|jwt|oauth", "react native|node|backend|app"),
        S("es13", "es", "technical", "¿Redis sirve para cachear el catálogo de productos o es demasiado?", "redis|caché|cache", "catálogo|catalogo|producto"),
        S("es14", "es", "technical", "Queremos pasar del monolito a microservicios. ¿Tiene sentido para un equipo de cuatro desarrolladores?", "microservicio|monolito", "equipo|cuatro|pequeñ|complej"),
        S("es15", "es", "technical", "Queremos un chatbot para atención al cliente que responda en español e inglés. ¿Qué tecnología recomendarías?", "chatbot|bot|asistente", "idioma|español|inglés|bilingüe|modelo|tecnolog"),
        S("es16", "es", "technical", "Nuestras imágenes de Docker pesan casi dos gigas. ¿Cómo las reducimos?", "docker|imagen", "multi-stage|alpine|capa|tamaño|menor|slim"),
        S("es17", "es", "correction", "Necesitamos una app para iPhone. Bueno, no, perdón, Android primero, casi todos los repartidores usan Android.", "android"),
        S("es18", "es", "correction", "El presupuesto es de unos diez mil, bueno, quizá quince si el alcance tiene sentido.", "presupuesto|quince|15|alcance|mil"),
        S("es19", "es", "correction", "Usamos MySQL, digo, lo usábamos, ahora todo está en Postgres.", "postgres|base de datos"),
        S("es20", "es", "interruption", "Entonces el problema es que el checkout, espera, déjame volver atrás. Nuestro proveedor de pagos es Stripe y algunos pagos fallan sin avisar. ¿Lo podrías investigar?", "stripe|pago|checkout", "log|webhook|error|monitor|investig"),
        S("es21", "es", "interruption", "Estábamos pensando en, mmm, vale, la pregunta de verdad es si puedes mantener la aplicación después del lanzamiento.", "manten|soporte|lanzamiento|después"),
        S("es22", "es", "incomplete", "Necesitamos algo que pueda, o sea, gestionar las reservas y", "reserva|agenda|cita|calendario"),
        S("es23", "es", "incomplete", "El panel tiene que mostrar las ventas y los", "panel|ventas|informe|indicador|dashboard"),
        S("es24", "es", "incomplete", "Y para la versión móvil estábamos pensando quizá", "móvil|movil|app|aplicaci|versión"),
        S("es25", "es", "budget", "Siendo sinceros, el presupuesto es ajustado, unos cinco mil dólares. ¿Es realista un MVP con app y panel de administración?", "presupuesto|mvp|alcance|prioriz|fase|funcionalidad", "app|panel|aplicaci"),
        S("es26", "es", "timeline", "Tenemos una demo con inversores en seis semanas. ¿Podríamos tener algo funcionando para entonces?", "seis semanas|demo|semanas|plazo", "alcance|mvp|prioriz|funcionalidad"),
        S("es27", "es", "concern", "La última agencia que contratamos no cumplió ningún plazo. ¿Cómo te aseguras de que no vuelva a pasar?", "plazo|cronograma|entrega|tiempo", "actualiza|hito|comunica|demo|transparen|reunión"),
        S("es28", "es", "concern", "Nos preocupa mucho la seguridad de los datos de nuestros pacientes. ¿Cómo manejarías eso?", "segur|datos|paciente", "cifr|encript|acceso|normativ|cumplim|auditor|permis"),
        S("es29", "es", "concern", "¿Y si te enfermas o desapareces en medio del proyecto?", "document|código|repositorio|acceso|continuidad"),
        S("es30", "es", "technical", "¿Se puede integrar nuestro ERP con Salesforce para que los pedidos entren automáticamente?", "erp|salesforce", "integra|api|sincroniz|automát|automat"),
        S("es31", "es", "price", "¿Cuánto nos costaría más o menos mantener la plataforma cada mes después del lanzamiento?", "mantenimiento|mantener|mes|mensual|costo|coste"),
        S("es32", "es", "short", "¿Firmas acuerdos de confidencialidad?", "confidencial|acuerdo|nda|firm"),
        S("es33", "es", "long", "Ahora nuestro equipo de soporte contesta unos trescientos correos al día, la mayoría sobre plazos de entrega y devoluciones, y queremos reducir esa carga sin que el cliente se sienta ignorado. ¿Qué sugieres?", "soporte|correo|cliente", "automat|faq|chatbot|autoservicio|plantilla|centro de ayuda"),
        S("es34", "es", "timeline", "Si empezáramos en enero, ¿cuándo estaría lista la primera versión?", "enero|versión|lista|plazo|semana|alcance|depende"),
    };

    /// <summary>
    /// 0.5.2: statements without a question mark, where the customer talks about themselves or their business. The
    /// 102 inquiries above are nearly all questions; on statements like these the 1.5B model repeated the customer or
    /// answered as if it were the customer ("I translate videos from Japanese to English…"). Run with --set statements.
    /// </summary>
    public static readonly LlmBench.Scenario[] Statements =
    {
        S("st-en01", "en", "statement", "I translate videos from Japanese to English, adapting the meaning, tone and cultural nuances.", "subtitle|translat|japanese|nuance|cultur|context|tone"),
        S("st-en02", "en", "statement", "I've been working as a freelance video editor for about eight years, mostly YouTube channels and some corporate clients.", "edit|video|youtube|channel|client|workflow"),
        S("st-en03", "en", "statement", "We run a small bakery chain with four stores and we're starting to take orders online.", "bakery|store|order|online"),
        S("st-en04", "en", "statement", "Our team is five developers and we mostly work with Django and Vue.", "django|vue|team|developer"),
        S("st-en05", "en", "statement", "So basically we sell handmade furniture, and most of our customers find us through Instagram.", "furniture|instagram|customer|handmade|social"),
        // About 30 seconds of continuous speech (the live response must keep up while the customer is still talking).
        S("st-en06", "en", "statement", "Let me give you a bit of background. I translate videos from Japanese to English, mostly anime and documentaries, and I adapt the meaning, tone and cultural nuances so the subtitles feel natural. Right now I do everything by hand. I watch the video, write the subtitles in a text editor, and then fix the timing in a separate tool, and a twenty minute episode takes me about six hours. My clients keep asking for faster turnaround, so I have been wondering whether some of that could be automated without losing quality.", "subtitle|timing|automat|translat|tool|workflow"),
        S("st-pt01", "pt", "statement", "Eu traduzo vídeos do japonês para o português, adaptando o sentido, o tom e as nuances culturais.", "legenda|tradu|japonês|nuance|cultur|contexto|tom"),
        S("st-pt02", "pt", "statement", "Trabalho como editor de vídeo freelancer há uns oito anos, principalmente para canais do YouTube.", "edi|vídeo|youtube|canal|cliente"),
        S("st-pt03", "pt", "statement", "A gente tem uma rede pequena de padarias, com quatro lojas, e estamos começando a vender pela internet.", "padaria|loja|pedido|internet|online|venda"),
        S("st-pt04", "pt", "statement", "Nossa equipe tem cinco desenvolvedores e a gente trabalha principalmente com Django e Vue.", "django|vue|equipe|desenvolvedor"),
        S("st-pt05", "pt", "statement", "Então, a gente vende móveis artesanais e a maioria dos clientes chega pelo Instagram.", "móve|instagram|cliente|artesana|rede"),
        S("st-es01", "es", "statement", "Traduzco videos del japonés al español, adaptando el significado, el tono y los matices culturales.", "subtítulo|tradu|japonés|matiz|cultur|contexto|tono"),
        S("st-es02", "es", "statement", "Trabajo como editor de video freelance desde hace unos ocho años, sobre todo para canales de YouTube.", "edi|video|youtube|canal|cliente"),
        S("st-es03", "es", "statement", "Tenemos una pequeña cadena de panaderías con cuatro tiendas y estamos empezando a vender por internet.", "panader|tienda|pedido|internet|online|venta"),
        S("st-es04", "es", "statement", "Nuestro equipo tiene cinco desarrolladores y trabajamos sobre todo con Django y Vue.", "django|vue|equipo|desarrollador"),
        S("st-es05", "es", "statement", "Bueno, vendemos muebles artesanales y la mayoría de los clientes nos encuentra por Instagram.", "mueble|instagram|cliente|artesana|red"),
    };
}
