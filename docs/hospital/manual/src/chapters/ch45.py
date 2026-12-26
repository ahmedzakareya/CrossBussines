ID = 'homereadings'
AR_NUM, EN_NUM, EN_NUM_TOC = 'الفصل الخامس والأربعون', 'CHAPTER FORTY-FIVE', 'Chapter 45'
AR_TITLE, EN_TITLE = 'القراءات المنزلية: ضغط الدم وسكّر الدم من بوابة المريض إلى ملفه', 'Home readings: blood pressure and blood sugar from the patient portal into the file'
AR_TOC, EN_TOC = 'القراءات المنزلية من بوابة المريض', 'Home readings from the patient portal'
AR_RUN, EN_RUN = 'الفصل الخامس والأربعون · القراءات المنزلية', 'Chapter 45 · Home readings'
AR_PATH = 'الطريق: <b>بوابة المريض &gt; قواعد الحجز</b> لتشغيلها وحدودها؛ وفي البوابة صفحة <b>القراءات المنزلية</b>؛ وعند الطبيب تبويب <b>العلامات الحيوية</b> في ملف المريض'
EN_PATH = 'The way: <b>Patient portal &gt; Booking rules</b> to turn it on and set its limits; in the portal, the <b>Home readings</b> page; for the doctor, the <b>Vital signs</b> tab of the patient file'
F = lambda n, name, cap, w='': f'  <figure><img src="img/{n}-hr-{name}.png" alt=""{w}><figcaption><span class="fn">الشكل 0</span>{cap}</figcaption></figure>'
G = lambda n, name, cap, w='': f'  <figure><img src="img/en/{n}-hr-{name}.png" alt=""{w}><figcaption><span class="fn">Figure 0.</span>{cap}</figcaption></figure>'
W = lambda p: f' style="width:{p}%;margin:0 auto"'

AR = '\n'.join([
'  <p class="open"><span class="w">يقيس</span> كثير من المرضى ضغط الدم أو سكّر الدم في المنزل بجهاز صغير. وتتيح البوابة للمريض أن يُدخل هذه القراءات بنفسه، فتصل إلى ملفه، ويراها طبيبه بجانب قراءات المستشفى. ولا تُعامَل القراءة المنزلية معاملة قراءة القسم: لا تتحقق منها ممرضة، ولا تُحتسب في مؤشر الإنذار المبكر NEWS2، ولا يتابعها أحد لحظة وصولها.</p>',
'  <h3>التشغيل والحدود</h3>',
'  <p>الميزة متوقفة في البداية. ويشغّلها المسؤول من <b>بوابة المريض &gt; قواعد الحجز</b>، في بطاقة <b>القراءات المنزلية</b>، بمفتاح <b>يُدخل المرضى قراءاتهم المنزلية</b>. وفي البطاقة نفسها تُحدَّد وحدة إدخال سكّر الدم (mg/dL أو mmol/L)، والمدة التي يجوز فيها إدخال القراءة بعد قياسها (30 يومًا في البداية)، والحد الأدنى والأعلى لكل قيمة: الضغط الانقباضي (العلوي) من 60 إلى 260، والانبساطي (السفلي) من 30 إلى 160، والنبض من 30 إلى 220، وسكّر الدم من 20 إلى 600 mg/dL.</p>',
'  <p>وإذا كُتب حد أعلى لا يزيد على الحد الأدنى، رُفض الحفظ وظهر السبب بالأحمر تحت الحقل نفسه: «يجب أن يكون الحد الأعلى أكبر من الأدنى».</p>',
F(531, 'settings', 'بطاقة القراءات المنزلية بعد تشغيلها، بحدودها الافتراضية.'),
'  <p>ولا يُدخل القراءات إلا حساب موثَّق مربوط بملف مريض. فالحساب الذي سجّله المريض بنفسه يوثّقه مكتب الاستقبال أولًا من شاشة <b>طلبات بوابة المريض</b>، بمطابقته مع ملف المريض.</p>',
'  <h3>إدخال القراءة في البوابة</h3>',
'  <p>بعد التشغيل تظهر للمريض في قائمة البوابة صفحة <b>القراءات المنزلية</b>. يختار ما قاسه: <b>ضغط الدم</b> أو <b>سكّر الدم</b>. فللضغط يكتب الانقباضي والانبساطي، والنبض إن أراد. ولسكّر الدم يكتب القراءة بالوحدة التي اختارها المستشفى، ويختار توقيتها بالنسبة إلى الوجبة (صائم مثلًا). ثم يكتب وقت القياس، ويضغط <b>إرسال القراءة</b>، فتسأله نافذة تأكيد قبل الإرسال.</p>',
'  <p>والقراءة الخارجة عن الحدود تُرفض، ويظهر السبب بالأحمر تحت حقلها. وكذلك وقت قياس في المستقبل، أو أقدم من المدة المسموح بها، أو ضغط انبساطي لا يقل عن الانقباضي.</p>',
F(532, 'refusal', 'ضغط انقباضي 300: رُفض تحت حقله، لأن الحد من 60 إلى 260.'),
'  <p>وبعد الإرسال تظهر رسالة «أُرسلت قراءتك إلى ملفك»، وتُضاف القراءة إلى قائمة <b>قراءاتي</b> (آخر ثلاثين قراءة). وتعرض أعلى الصفحة عدد القراءات، وآخر ضغط، وآخر سكّر. وفي أسفل النموذج تذكير بأن القراءة لا تُتابَع لحظة وصولها، وأن على من يشعر بتوعّك أن يتصل بالطوارئ ولا ينتظر ردًّا.</p>',
F(533, 'list', 'البوابة بعد الإرسال: القراءة في القائمة، ورسالة التأكيد في الأعلى.'),
'  <p>وإذا أُرسلت القراءة نفسها مرتين، لانقطاع الشبكة مثلًا، حُفظت مرة واحدة. وتُحفظ القراءة في ملف صاحب الحساب وحده: ولا يقبل الخادم من الصفحة رقم مريض أو حساب أو شركة. وتُحفظ قراءات السكّر بوحدة mg/dL دائمًا؛ فما يُكتب بوحدة mmol/L يُضرب في 18.</p>',
'  <h3>ما يراه الطبيب</h3>',
'  <p>في تبويب <b>العلامات الحيوية</b> بملف المريض قسم مستقل عنوانه <b>القراءات المنزلية من بوابة المرضى</b>، وبجانبه عدد القراءات. وتحته تنبيه بأن المريض أدخلها من جهاز منزلي، وأن ممرضة لم تتحقق منها، وأنها لا تُحتسب في NEWS2. وفي القسم ثلاثة رسوم: الضغط، والنبض، وسكّر الدم. وإذا كانت القراءات كلها في ست وثلاثين ساعة أو أقل، عرض محور الوقت الساعات. وتحت الرسوم جدول بكل قراءة، وتحت وقت كل قراءة شارة «منزلية · من البوابة».</p>',
F(534, 'doctor', 'قسم القراءات المنزلية في ملف المريض: ثلاثة رسوم، وجدول عليه شارة المصدر.', W(70)),
])

EN = '\n'.join([
'  <p class="open"><span class="w">Many</span> patients measure their blood pressure or blood sugar at home with a small device. The portal lets the patient enter these readings themselves: they reach the patient\'s file, and the doctor sees them beside the hospital\'s readings. A home reading is not treated like a ward reading: no nurse checks it, it is never counted in the NEWS2 early-warning score, and nobody watches it as it arrives.</p>',
'  <h3>Turning it on, and the limits</h3>',
'  <p>The feature starts off. An administrator turns it on from <b>Patient portal &gt; Booking rules</b>, in the <b>Home readings</b> card, with the <b>Patients enter home readings</b> switch. The same card sets the unit blood sugar is entered in (mg/dL or mmol/L), how many days after measuring a reading may still be entered (30 at first), and the lowest and highest value of each field: systolic (upper) 60 to 260, diastolic (lower) 30 to 160, pulse 30 to 220, and blood sugar 20 to 600 mg/dL.</p>',
'  <p>An upper limit that is not above the lower one is refused, and the reason shows in red under that field: "The upper limit must be above the lower one".</p>',
G(531, 'settings', 'The Home readings card turned on, with its default limits.'),
'  <p>Only a verified account linked to a patient file can enter readings. An account the patient registered themselves is first verified by the front desk from the <b>Portal requests</b> screen, by matching it to the patient\'s file.</p>',
'  <h3>Entering a reading in the portal</h3>',
'  <p>Once it is on, the patient\'s portal menu shows a <b>Home readings</b> page. The patient chooses what they measured: <b>Blood pressure</b> or <b>Blood sugar</b>. For blood pressure they type the systolic and diastolic values, and the pulse if they wish. For blood sugar they type the reading in the hospital\'s unit and choose when it was taken against a meal (fasting, for example). Then they enter the time of measuring and press <b>Send the reading</b>, and a confirmation window asks before it is sent.</p>',
'  <p>A reading outside the limits is refused, with the reason in red under its field. So is a measuring time in the future or older than the allowed days, and a diastolic value that is not below the systolic one.</p>',
G(532, 'refusal', 'A systolic value of 300, refused under its field, as the limit is 60 to 260.'),
'  <p>After sending, "Your reading was sent to your file" appears, and the reading joins the <b>My readings</b> list (the latest thirty). The top of the page shows the number of readings, the latest blood pressure and the latest blood sugar. Below the form, a reminder says that a reading is not watched as it arrives, and that anyone who feels unwell should call the emergency services and not wait for a reply.</p>',
G(533, 'list', 'The portal after sending: the reading in the list, with the confirmation at the top.'),
'  <p>If the same reading is sent twice, after a network drop for example, it is saved once. A reading is saved only in the account holder\'s own file: the server takes no patient, account or company number from the page. Blood sugar is always stored in mg/dL; a value typed in mmol/L is multiplied by 18.</p>',
'  <h3>What the doctor sees</h3>',
'  <p>The <b>Vital signs</b> tab of the patient file has a separate section, <b>Home readings from the patient portal</b>, with the number of readings beside it. Under the heading, a note says the patient entered them from a home device, that no nurse checked them, and that they are never counted in NEWS2. The section has three charts: blood pressure, pulse and blood sugar. When all the readings fall within thirty-six hours, the time axis shows hours. Below the charts is a table of every reading, with a "Home · from the portal" badge under each reading\'s time.</p>',
G(534, 'doctor', 'The home readings section of the patient file: three charts, and a table with the source badge.', W(70)),
])
