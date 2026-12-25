ID = 'case6'
AR_NUM, EN_NUM, EN_NUM_TOC = 'الفصل الثاني والأربعون', 'CHAPTER FORTY-TWO', 'Chapter 42'
AR_TITLE, EN_TITLE = 'الحالة السادسة: متابعة الحمل، زيارة في الأسبوع العشرين', 'Case six: antenatal care, a visit at twenty weeks'
AR_TOC, EN_TOC = 'الحالة السادسة: متابعة الحمل', 'Case six: antenatal care'
AR_RUN, EN_RUN = 'الفصل الثاني والأربعون · الحالة السادسة', 'Chapter 42 · Case six'
AR_PATH = 'الطريق: <b>الأطباء والعاملون ← الممارسون الصحيون</b> لإضافة الطبيبة وأيامها، و<b>المرضى والاستقبال ← مكتب الاستقبال</b> للزيارة الفورية، و<b>العيادات ← متابعة الحمل</b> لزيارة المتابعة، و<b>الصيدلية ← قائمة الصرف</b> لمراجعة الوصفة'
EN_PATH = 'The way: <b>Doctors &amp; staff › Practitioners</b> to add the doctor and her days, <b>Patients &amp; front desk › Front desk</b> for the walk-in, <b>Clinics › Antenatal care</b> for the antenatal visit, and <b>Pharmacy › Dispensing queue</b> for the prescription\'s review'
F = lambda n, name, cap, w='': f'  <figure><img src="img/{n}-case6-{name}.png" alt=""{w}><figcaption><span class="fn">الشكل 0</span>{cap}</figcaption></figure>'
G = lambda n, name, cap, w='': f'  <figure><img src="img/en/{n}-case6-{name}.png" alt=""{w}><figcaption><span class="fn">Figure 0.</span>{cap}</figcaption></figure>'
W = lambda p: f' style="width:{p}%;margin:0 auto"'

AR = '\n'.join([
'  <p class="open"><span class="w">مريضة</span> تجربة حمل (MRN-100040، بيانات اختبار) في الثلاثين، حامل في الأسبوع العشرين بحملها الأول، وحملها مسجَّل في النظام برقم PG-000002 وآخر دورة شهرية لها في 2026-08-07. يأخذ هذا الفصل زيارة متابعتها من أولها إلى آخرها: إضافة طبيبة النساء والتوليد وأيامها، والزيارة الفورية، وزيارة المتابعة بقياساتها، والكشف والتشخيص والوصفة والتوقيع، ثم مراجعة الصيدلي.</p>',
'  <h3>طبيبة النساء والتوليد</h3>',
'  <p>كان في المستشفى قسم للنساء والتوليد، لكن لم يكن فيه طبيب، فلم تظهر أي طبيبة نساء في مواعيد الزيارة الفورية. ويُضاف الطبيب من <b>الأطباء والعاملون ← الممارسون الصحيون</b> ثم <b>إضافة</b>: الاسم بالعربية والإنجليزية، والمسمى، والقسم، ونوع التعاقد، وأيام العمل وساعاتها ومدة الكشف لكل مريض. وربطه بموظف اختياري، فالطبيب الزائر لا يكون موظفًا. ويسأل النظام قبل الحفظ مسمّيًا الطبيب.</p>',
'  <p>وفي الاختبار أُضيفت د. نهى منصور (بيانات اختبار)، أخصائية النساء والتوليد، أيام الأحد والثلاثاء والخميس والجمعة من 16:00 إلى 22:00، لكل مريضة عشرون دقيقة. ثم بُدئ جدولها الأسبوعي من صفحتها، فصارت لكل يوم فترته.</p>',
F(404, 'doctor', 'أيام تواجد الطبيبة: أربعة أيام في الأسبوع من 16:00 إلى 22:00.', W(40)),
'  <p>ثم حُجزت للمريضة زيارة فورية مع الطبيبة من <b>مكتب الاستقبال</b>، وسأل النظام «حجز مريضة تجربة حمل الساعة 19:20 وتسجيل حضورها الآن؟»، فكان الموعد 189 والزيارة 99.</p>',
'  <h3>زيارة المتابعة</h3>',
'  <p>تُفتح صفحة الحمل من <b>العيادات ← متابعة الحمل</b>. وتعرض عمر الحمل اليوم بالأسابيع والأيام، والثلث، والحمل والولادة والإجهاض، وموعد الولادة المتوقع، وهو من السونار إن سُجِّل، وإلا فآخر دورة شهرية وأربعون أسبوعًا. ويفتح زر <b>تسجيل زيارة</b> نموذج الزيارة: التاريخ، والضغط، والوزن، وارتفاع قاع الرحم، ونبض الجنين، والزلال في البول، والزيارة القادمة، وملاحظات. ويسأل النظام قبل الحفظ «هل تحفظ زيارة المتابعة هذه لمريضة تجربة حمل؟».</p>',
F(405, 'ancform', 'زيارة المتابعة: الضغط 112/70، والوزن 64 كغ، وارتفاع قاع الرحم 20 سم، ونبض الجنين 145، والزلال سلبي، والزيارة القادمة 2027-01-22.', W(60)),
'  <p>وتظهر الزيارة في جدول المتابعة بعمر الحمل يومها، 20+0. ويضع النظام في عمود التنبيهات ما يستدعي الانتباه، كارتفاع الضغط مع الزلال بعد الأسبوع العشرين. ولم يكن في هذه الزيارة تنبيه لأن قياساتها طبيعية.</p>',
F(406, 'preg', 'صفحة الحمل PG-000002: الثلث الثاني، و20+0، وموعد الولادة المتوقع 2027-05-14، والزيارة الأولى في جدول المتابعة.', W(80)),
'  <p>وكان جدول المتابعة يعرض الزلال برمزه المخزن «Neg»، فصار يقول «سلبي» و«أثر». وجدول الزيارات أعرض من بطاقته، فلا يظهر عمود التنبيهات والملاحظات إلا بالتمرير، ويجري تصحيح ذلك.</p>',
'  <h3>الكشف والتشخيص والوصفة</h3>',
'  <p>في شاشة الكشف كتبت الطبيبة الشكوى «متابعة حمل روتينية في الأسبوع العشرين، دون شكوى»، والخطة: حمض الفوليك يوميًا، والمتابعة بعد أربعة أسابيع، وفحص السونار التفصيلي بين الأسبوعين 20 و22. واختارت التشخيص الرئيسي Z34.90 «متابعة حمل طبيعي».</p>',
F(407, 'dx', 'التشخيص الرئيسي Z34.90 «متابعة حمل طبيعي».', W(55)),
'  <p>ولا تحمل صيدلية المستشفى حمض الفوليك ولا الحديد، فليس في قائمة أدويتها إلا عشرة أصناف. فكتبت الطبيبة اسم الدواء بنفسها، وتقبل الروشتة دواءً غير متوفر في الصيدلية، فيشتريه المريض من الخارج ولا يُحتسب على الفاتورة. وكتبت الجرعة «قرص واحد يوميًا طوال الحمل» بالعربية والإنجليزية. ولمتابعة الحمل يلزم أن يُضاف حمض الفوليك والحديد إلى مخزون الصيدلية.</p>',
F(408, 'rx', 'الروشتة: حمض الفوليك 400 ميكروغرام، غير متوفر في الصيدلية، قرص واحد يوميًا طوال الحمل.', W(55)),
'  <p>ثم ضغطت <b>توقيع وإغلاق الزيارة</b>، وسأل النظام «توقيع وإغلاق هذه الزيارة؟ لا يمكن تعديلها بعد ذلك.». ومع التوقيع أُضيف الكشف على الفاتورة BILL-000107، ووصلت الروشتة إلى الصيدلية برقم RX-000022.</p>',
'  <h3>مراجعة الصيدلي</h3>',
'  <p>في <b>الصيدلية ← قائمة الصرف</b> تظهر الروشتة RX-000022 بخطواتها الثلاث، والسطر عليه «غير متوفر بالصيدلية — يشتريه المريض من الخارج ولا يُحتسب»، فلا شيء يُصرف من المخزون.</p>',
F(409, 'review', 'الروشتة RX-000022 في قائمة الصرف، والخطوة الأولى مراجعة الصيدلي.', W(80)),
'  <p>وبطاقة <b>الصورة السريرية</b> في مراجعة الصيدلي لم تكن تقول إن المريضة حامل، وقالت عن الوزن «غير مسجل» مع أنه كُتب في زيارة المتابعة. فصارت تعرض سطر <b>الحمل</b> بعمر الحمل والثلث، من قواعد متابعة الحمل نفسها، وتأخذ الوزن من زيارة المتابعة أيضًا إن كانت أحدث، وتقول «من زيارة متابعة الحمل». وتنبيهات الأدوية في الحمل موجودة في فحص سلامة الدواء: الدواء الممنوع في الحمل يُمنع، والذي يحتاج حذرًا يُنبَّه عليه، لكل دواء له بطاقة في قائمة الأدوية.</p>',
F(410, 'clinical', 'الصورة السريرية بعد التصحيح: الوزن 64 كغ من زيارة متابعة الحمل، والحمل 20+0 في الثلث الثاني.', W(35)),
'  <p>وما زالت قيم هذه البطاقة تُكتب من اليسار إلى اليمين في الواجهة العربية، فيظهر العمر «30 سنة» والحمل «20+0 · الثلث 2» بترتيب مقلوب، ويجري تصحيح ذلك.</p>',
'  <aside class="box"><dl>',
'    <dt>الطبيبة</dt><dd>د. نهى منصور (بيانات اختبار)، أخصائية النساء والتوليد · الأحد والثلاثاء والخميس والجمعة 16:00–22:00</dd>',
'    <dt>الحمل</dt><dd>PG-000002 · آخر دورة 2026-08-07 · موعد الولادة 2027-05-14 · زيارة المتابعة 3</dd>',
'    <dt>الزيارة</dt><dd>الموعد 189 · الزيارة 99</dd>',
'    <dt>التشخيص</dt><dd>Z34.90 متابعة حمل طبيعي</dd>',
'    <dt>الروشتة</dt><dd>RX-000022 · حمض الفوليك 400 ميكروغرام، غير متوفر في الصيدلية</dd>',
'    <dt>الفاتورة</dt><dd>BILL-000107، مفتوحة: الكشف</dd>',
'  </dl></aside>',
])

EN = '\n'.join([
'  <p class="open"><span class="w">Test</span> Patient Pregnancy (MRN-100040, test data) is thirty and twenty weeks into her first pregnancy, which is recorded in the system as PG-000002, with her last menstrual period on 2026-08-07. This chapter takes her antenatal visit from start to end: adding the obstetrics and gynaecology doctor and her days, the walk-in, the antenatal visit with its measurements, the consultation, the diagnosis, the prescription and the signature, then the pharmacist\'s review.</p>',
'  <h3>The obstetrics and gynaecology doctor</h3>',
'  <p>The hospital had an obstetrics and gynaecology department, but no doctor in it, so no obstetrician showed among the walk-in slots. A doctor is added from <b>Doctors &amp; staff › Practitioners</b>, then <b>Add</b>: the name in Arabic and English, the title, the department, the engagement, the working days and hours, and the minutes per patient. Linking the doctor to an employee is optional, since a visiting doctor is not an employee. The system asks before saving, naming the doctor.</p>',
'  <p>In the test, Dr Noha Mansour (test data), specialist in obstetrics and gynaecology, was added for Sunday, Tuesday, Thursday and Friday from 16:00 to 22:00, twenty minutes per patient. Her weekly schedule was then started from her page, so each day has its own session.</p>',
G(404, 'doctor', 'The doctor\'s weekly presence: four days a week from 16:00 to 22:00.', W(40)),
'  <p>The patient was then booked as a walk-in with the doctor from the <b>Front desk</b>. The system asked «Book Test Patient Pregnancy at 19:20 and check her in now?», and the visit became appointment 189, encounter 99.</p>',
'  <h3>The antenatal visit</h3>',
'  <p>The pregnancy page opens from <b>Clinics › Antenatal care</b>. It shows the gestational age today in weeks and days, the trimester, the gravida, para and abortions, and the due date: from the ultrasound when one is recorded, otherwise the last menstrual period plus forty weeks. <b>Record a visit</b> opens the visit form: the date, the blood pressure, the weight, the fundal height, the fetal heart rate, the urine protein, the next visit and notes. The system asks before saving «Save this antenatal visit of Test Patient Pregnancy?».</p>',
G(405, 'ancform', 'The antenatal visit: BP 112/70, weight 64 kg, fundal height 20 cm, fetal heart 145, urine protein negative, next visit 2027-01-22.', W(60)),
'  <p>The visit shows in the visits table with the gestational age that day, 20+0. In the warnings column the system puts what needs attention, such as a raised blood pressure with protein in the urine after twenty weeks. This visit had no warning, as its measurements were normal.</p>',
G(406, 'preg', 'Pregnancy PG-000002: second trimester, 20+0, due 2027-05-14, and the first visit in the visits table.', W(80)),
'  <p>The visits table showed the urine protein as its stored code «Neg»; it now says «Negative» and «Trace». The visits table is also wider than its card, so the warnings and notes columns show only by scrolling; this is being corrected.</p>',
'  <h3>The consultation, the diagnosis and the prescription</h3>',
'  <p>On the consultation the doctor wrote the complaint, «routine antenatal follow-up at twenty weeks, no complaint», and the plan: folic acid daily, follow-up in four weeks, and the detailed anomaly scan between weeks 20 and 22. She chose the primary diagnosis Z34.90 «Encounter for supervision of normal pregnancy».</p>',
G(407, 'dx', 'The primary diagnosis Z34.90 «Encounter for supervision of normal pregnancy».', W(55)),
'  <p>The hospital pharmacy holds neither folic acid nor iron: its formulary has only ten items. So the doctor typed the medicine\'s name herself. The prescription accepts a medicine the pharmacy does not stock; the patient buys it outside and it is not charged on the bill. She wrote the directions «one tablet daily throughout the pregnancy» in Arabic and English. For antenatal care, folic acid and iron need to be added to the pharmacy\'s stock.</p>',
G(408, 'rx', 'The prescription: folic acid 400 micrograms, not stocked by the pharmacy, one tablet daily throughout the pregnancy.', W(55)),
'  <p>She then pressed <b>Sign &amp; close visit</b>, and the system asked whether to sign and close the visit, which cannot be changed afterwards. The signature put the consultation on bill BILL-000107 and sent the prescription to the pharmacy as RX-000022.</p>',
'  <h3>The pharmacist\'s review</h3>',
'  <p>In <b>Pharmacy › Dispensing queue</b> prescription RX-000022 shows with its three steps, and its line says «is not stocked — the patient buys it outside; it is not charged», so nothing leaves the stock.</p>',
G(409, 'review', 'Prescription RX-000022 in the dispensing queue, the first step being the pharmacist\'s review.', W(80)),
'  <p>The <b>Clinical picture</b> card of the pharmacist\'s review did not say that the patient was pregnant, and said «Not recorded» for the weight although it was written at the antenatal visit. It now shows a <b>Pregnancy</b> line with the gestational age and trimester, from the antenatal rules themselves, and also takes the weight from the antenatal visit when that is the newer one, saying «from the antenatal visit». The drug warnings for pregnancy live in the drug-safety check: a medicine to be avoided in pregnancy is blocked, and one that needs caution is flagged, for every medicine that has a card in the drug list.</p>',
G(410, 'clinical', 'The clinical picture after the correction: weight 64 kg from the antenatal visit, and the pregnancy at 20+0 in the second trimester.', W(35)),
'  <p>In the Arabic screen this card still lays its values out left to right, so the age and the pregnancy read in reverse order there; this is being corrected.</p>',
'  <aside class="box"><dl>',
'    <dt>Doctor</dt><dd>Dr Noha Mansour (test data), specialist in obstetrics and gynaecology · Sunday, Tuesday, Thursday and Friday 16:00–22:00</dd>',
'    <dt>Pregnancy</dt><dd>PG-000002 · LMP 2026-08-07 · due 2027-05-14 · antenatal visit 3</dd>',
'    <dt>Visit</dt><dd>Appointment 189 · encounter 99</dd>',
'    <dt>Diagnosis</dt><dd>Z34.90 Encounter for supervision of normal pregnancy</dd>',
'    <dt>Prescription</dt><dd>RX-000022 · folic acid 400 micrograms, not stocked by the pharmacy</dd>',
'    <dt>Bill</dt><dd>BILL-000107, open: the consultation</dd>',
'  </dl></aside>',
])
