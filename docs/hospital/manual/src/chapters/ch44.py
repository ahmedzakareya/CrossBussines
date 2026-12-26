ID = 'comm'
AR_NUM, EN_NUM, EN_NUM_TOC = 'الفصل الرابع والأربعون', 'CHAPTER FORTY-FOUR', 'Chapter 44'
AR_TITLE, EN_TITLE = 'التواصل داخل المستشفى: البحث في الرسائل، ومكالمات لا تقطعها إعادة التشغيل، وسؤال المساعد', 'Communication inside the hospital: searching messages, calls a restart does not cut, and asking the assistant'
AR_TOC, EN_TOC = 'التواصل: البحث والمكالمات والمساعد', 'Communication: search, calls and the assistant'
AR_RUN, EN_RUN = 'الفصل الرابع والأربعون · التواصل', 'Chapter 44 · Communication'
AR_PATH = 'الطريق: <b>عام ← المحادثات</b> للمحادثات والمكالمات والبحث فيها، وزر <b>المساعد</b> المستدير في أسفل الصفحة لسؤاله'
EN_PATH = 'The way: <b>General › Chat</b> for conversations, calls and searching them, and the round <b>Assistant</b> button at the bottom of the page to ask it'
F = lambda n, name, cap, w='': f'  <figure><img src="img/{n}-comm-{name}.png" alt=""{w}><figcaption><span class="fn">الشكل 0</span>{cap}</figcaption></figure>'
G = lambda n, name, cap, w='': f'  <figure><img src="img/en/{n}-comm-{name}.png" alt=""{w}><figcaption><span class="fn">Figure 0.</span>{cap}</figcaption></figure>'
W = lambda p: f' style="width:{p}%;margin:0 auto"'

AR = '\n'.join([
'  <p class="open"><span class="w">يتواصل</span> العاملون في المستشفى بالرسائل والمكالمات من شاشة <b>المحادثات</b>: محادثة بين شخصين، أو مجموعة لفريق. ويشرح هذا الفصل ثلاثة أمور: كيف يُبحث في الرسائل، وما يحدث للمكالمة إذا أُعيد تشغيل الخادم في أثنائها، وكيف يُسأل المساعد عن رسالة. والأمثلة كلها بحسابين تجريبيين: د. ليلى كمال (حساب cairo.staff) وكاشير هايبر (حساب hyper1)، ورسائلهما بيانات اختبار.</p>',
'  <h3>البحث في الرسائل</h3>',
'  <p>في أعلى قائمة المحادثات مربع <b>ابحث في المحادثات والأشخاص</b>. تُكتب فيه كلمة من الرسالة، فتظهر الرسائل المطابقة، الأحدث أولًا، مع اسم المرسل والمحادثة والوقت. ويضغط المستخدم على النتيجة فتُفتح الرسالة في محادثتها.</p>',
'  <p>ولا يتأثر البحث باختلاف الكتابة: الهمزة وعدمها، والتاء المربوطة والهاء، والألف المقصورة والياء، و«ال» في أول الكلمة، والتشكيل والتطويل، والأرقام العربية والهندية. فمن كتب «المستشفي» وجد «مستشفى» و«المستشفى»، ومن كتب «الأشعة» وجد «اشعه». ويُبحث كذلك في نص الرسائل الصوتية بعد تفريغها.</p>',
F(524, 'search-fold', 'البحث عن «المستشفي» يجد رسالتين كُتبت الكلمة فيهما بصورتين مختلفتين.', W(38)),
'  <p>ولتضييق البحث تُضاف إلى الكلمة: <b>has:file</b> للرسائل التي فيها ملف، و<b>has:image</b> للصور، و<b>has:voice</b> للرسائل الصوتية، و<b>has:link</b> للروابط، و<b>has:any</b> لأي مرفق؛ و<b>since:2026-12-01</b> و<b>until:2026-12-31</b> لمدة محددة. وإذا كثرت النتائج ظهر زر لعرض المزيد.</p>',
F(525, 'search-has-file', 'البحث عن «مستشفى» في الرسائل التي فيها ملف: لا رسالة مطابقة.', W(38)),
'  <p>ولا يبحث المستخدم إلا في المحادثات التي هو عضو فيها، داخل شركته. فالمجموعة التي لم ينضم إليها، والقناة العامة التي لم يدخلها، لا يُبحث فيها. ولا يفرّق الرد بين محادثة لا يملك الدخول إليها ومحادثة غير موجودة.</p>',
'  <h3>المكالمة وإعادة تشغيل الخادم</h3>',
'  <p>يُعاد تشغيل الخادم أحيانًا لتثبيت تحديث، ويستغرق ذلك نحو دقيقة. وحالة الاتصال وحالة كل مكالمة محفوظتان في قاعدة البيانات، لا في ذاكرة الخادم، فلا تضيعان عند إعادة التشغيل. وما يراه المستخدم في الحالات الثلاث:</p>',
'  <p><b>مكالمة جارية.</b> تستمر المكالمة، ولا ينقطع الصوت ولا الصورة عند الطرفين، لأنهما متصلان مباشرة. ويعود كل طرف إلى الخادم وحده بعد عودته، فيجده يعرف المكالمة. وقد جُرّب ذلك بإعادة تشغيل استغرقت 56 ثانية في أثناء مكالمة بين الحسابين، فبقيت المكالمة جارية.</p>',
'  <p><b>طرف أغلق الصفحة والخادم متوقف.</b> تُنهى المكالمة عند آخر لحظة عُرف فيها الطرف حاضرًا، وتُحفظ في السجل بمدتها. ويرى الطرف الآخر عند عودة الاتصال «انتهت المكالمة أثناء انقطاع الاتصال — حُفظت في السجل». وإذا أُغلق الخادم إغلاقًا مفاجئًا فقد تُسجَّل المدة أقصر من الحقيقية بعشرين ثانية على الأكثر.</p>',
'  <p><b>مكالمة كانت ترن.</b> لا تبقى معلّقة: تُسجَّل مكالمة فائتة بسبب إعادة التشغيل، ويصل إلى المتصَل به إشعار واحد بها، ويظهر في سجل مكالماته زر <b>معاودة الاتصال</b>. وفي الاختبار اتصل كاشير هايبر بالدكتورة ليلى كمال قبل إعادة التشغيل بثوانٍ، فظهرت المكالمة فائتة بعد عودة الخادم بثوانٍ، ومعها إشعار واحد.</p>',
F(526, 'missed-restart', 'سجل مكالمات د. ليلى كمال: المكالمة التي قطعتها إعادة التشغيل تظهر فائتة، ومعها زر معاودة الاتصال.'),
'  <p>وتعيد المحادثات اتصالها وحدها كذلك: تحاول بعد ثانية، ثم ثانيتين، ثم أربع، ثم ثمانٍ، ثم ست عشرة، ثم كل ثلاثين ثانية، وتحاول فور عودة الشبكة أو عودة المستخدم إلى الصفحة. فلا يحتاج المستخدم إلى تحديث الصفحة بعد إعادة التشغيل.</p>',
'  <h3>سؤال المساعد عن رسالة</h3>',
'  <p>يُفتح المساعد بالزر المستدير في أسفل الصفحة، ويُسأل بجملة تذكر مكان البحث، مثل «ابحث في محادثاتي عن موعد الاجتماع» أو «ابحث في رسائلي عن الفاتورة». فيجيب بعدد الرسائل المطابقة، الأحدث أولًا، وبسطر لكل رسالة: المرسل والمحادثة، ومقتطف قصير حول الكلمة، ومنذ متى. والضغط على اسم المرسل يفتح الرسالة نفسها في محادثتها في نافذة جديدة، فتبقى المحادثة مع المساعد مفتوحة.</p>',
F(527, 'ask-mine', 'د. ليلى كمال تسأل «ابحث في محادثاتي عن الأشعة»: رسالتان من محادثتين.', W(70)),
'  <p>والمساعد يبحث بالبحث نفسه الذي في شاشة المحادثات، وبصلاحيات السائل نفسه، فلا يرى أكثر مما يراه السائل. وفي المثال كُتبت كلمة «جاهزة» في مجموعة ليس كاشير هايبر عضوًا فيها، فلما سُئل المساعد عنها من حساب كاشير هايبر أجاب «لم أجد رسالة بهذه الكلمات في محادثاتك»، ولم يذكر أن الكلمة موجودة في مكان آخر.</p>',
F(528, 'ask-not-member', 'كاشير هايبر يسأل عن كلمة لا توجد إلا في مجموعة ليس عضوًا فيها: لا نتيجة.', W(70)),
'  <p>ولا يعرض المساعد المحادثة كاملة، بل مقتطفًا من مئة وعشرين حرفًا على الأكثر. ولا يُرسَل شيء من الرسائل إلى أي نموذج ذكاء اصطناعي: المساعد يبني الجواب من نتائج البحث مباشرة. ولا تُحفظ الكلمات التي بحث عنها المستخدم في أي سجل.</p>',
])

EN = '\n'.join([
'  <p class="open"><span class="w">Hospital</span> staff talk by messages and calls from the <b>Chat</b> screen: a conversation between two people, or a group for a team. This chapter explains three things: how to search messages, what happens to a call when the server is restarted during it, and how to ask the assistant about a message. Every example uses two test accounts: Dr Laila Kamal (the cairo.staff account) and Hyper Cashier (the hyper1 account). Their messages are test data.</p>',
'  <h3>Searching messages</h3>',
'  <p>At the top of the conversation list is the <b>Search chats and people</b> box. Type a word from the message, and the matching messages appear, newest first, with the sender, the conversation and the time. Clicking a result opens the message in its conversation.</p>',
'  <p>Arabic spelling differences do not matter: a hamza or none, tāʾ marbūṭa or hāʾ, alif maqṣūra or yāʾ, a leading «ال», diacritics and tatweel, and Arabic-Indic or Western digits. Typing «المستشفي» finds «مستشفى» and «المستشفى», and typing «الأشعة» finds «اشعه». The text of voice messages is searched too, once it has been transcribed.</p>',
G(524, 'search-fold', 'Searching for «المستشفي» finds two messages that spell the word two different ways.', W(38)),
'  <p>To narrow a search, add to the word: <b>has:file</b> for messages with a file, <b>has:image</b> for pictures, <b>has:voice</b> for voice messages, <b>has:link</b> for links, <b>has:any</b> for any attachment; and <b>since:2026-12-01</b> and <b>until:2026-12-31</b> for a period. When there are many results, a button shows more.</p>',
G(525, 'search-has-file', 'Searching for «مستشفى» among messages with a file: no matching message.', W(38)),
'  <p>A person searches only the conversations they are a member of, inside their own company. A group they have not joined, or a public channel they have not entered, is not searched. The answer is the same for a conversation they cannot open and for one that does not exist.</p>',
'  <h3>A call and a server restart</h3>',
'  <p>The server is sometimes restarted to install an update, which takes about a minute. The connection state and the state of every call are kept in the database, not in the server\'s memory, so a restart does not lose them. What a person sees in each of the three cases:</p>',
'  <p><b>A call in progress.</b> The call goes on, and neither the sound nor the picture drops on either side, because the two sides are connected directly. Each side reconnects to the server by itself when it is back, and finds that it still knows the call. This was tried with a 56-second restart in the middle of a call between the two accounts, and the call stayed connected.</p>',
'  <p><b>One side closed the page while the server was down.</b> The call is ended at the last moment that side was known to be present, and it is saved in the log with its length. When the connection returns, the other side sees "The call ended while the connection was down — saved in the log". If the server was stopped abruptly, the length may be recorded up to twenty seconds short.</p>',
'  <p><b>A call that was ringing.</b> It is not left hanging: it is recorded as a call missed because of the restart, the person called gets exactly one notification of it, and their calls log shows a <b>Call back</b> button. In the test, Hyper Cashier called Dr Laila Kamal seconds before the restart. The call showed as missed a few seconds after the server came back, with one notification.</p>',
G(526, 'missed-restart', 'Dr Laila Kamal\'s calls log: the call cut by the restart shows as missed, with Call back.'),
'  <p>Conversations reconnect by themselves too: they try again after one second, then two, four, eight and sixteen, then every thirty seconds, and at once when the network returns or the person comes back to the page. Nobody needs to reload the page after a restart.</p>',
'  <h3>Asking the assistant about a message</h3>',
'  <p>The assistant opens from the round button at the bottom of the page. Ask it with a sentence that says where to look, such as «ابحث في محادثاتي عن موعد الاجتماع» or "search my chats for the invoice". It answers with the number of matching messages, newest first, and one line per message: the sender and the conversation, a short excerpt around the word, and how long ago. Clicking the sender\'s name opens that message in its conversation in a new tab, so the conversation with the assistant stays open.</p>',
G(527, 'ask-mine', 'Dr Laila Kamal asks «ابحث في محادثاتي عن الأشعة»: two messages from two conversations.', W(70)),
'  <p>The assistant uses the same search as the Chat screen, with the asker\'s own permissions, so it never sees more than the asker. In the example, the word «جاهزة» was written in a group Hyper Cashier is not a member of. When it was asked for from that account, the assistant answered "I found no message with those words in your conversations", and said nothing about the word existing elsewhere.</p>',
G(528, 'ask-not-member', 'Hyper Cashier asks for a word that exists only in a group that account is not in: no result.', W(70)),
'  <p>The assistant never shows a whole conversation, only an excerpt of at most 120 characters. Nothing from the messages is sent to any AI model: the assistant builds the answer straight from the search results. The words a person searched for are not kept in any log.</p>',
])
