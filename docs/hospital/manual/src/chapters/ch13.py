ID = 'ch13'
AR_NUM, EN_NUM, EN_NUM_TOC = 'الفصل الثالث عشر', 'CHAPTER THIRTEEN', 'Chapter 13'
AR_TITLE, EN_TITLE = 'الحالة الثانية: موعد الطبيب، والحضور، والتحقق من التأمين', 'Case two: the doctor\'s hours, the arrival and the insurance check'
AR_TOC, EN_TOC = 'الحالة الثانية: الحضور والتحقق من التأمين', 'Case two: arrival and the insurance check'
AR_RUN, EN_RUN = 'الفصل الثالث عشر · الحضور والتأمين', 'Chapter 13 · Arrival and insurance'
AR_PATH = 'الطريق: <b>الأطباء والعاملون ← الممارسون الصحيون</b> لأيام التواجد، ثم <b>المرضى والاستقبال ← مكتب الاستقبال</b> للحضور والتأمين'
EN_PATH = 'The way: <b>Doctors &amp; staff › Practitioners</b> for the days of presence, then <b>Patients &amp; front desk › Front desk</b> for the arrival and the insurance'
AR = '''
  <p class="open"><span class="w">لا</span> يُحجز موعد لطبيب إلا في فترة من فترات تواجده. وكان الدكتور خالد حسن، طبيب الباطنة، يعمل من الثامنة صباحًا إلى الثانية ظهرًا فقط، فلم يبقَ له يوم الثلاثاء موعد فارغ. تُضاف الفترة من صفحة الطبيب، في بطاقة <b class="ui">أيام التواجد</b>: يُضغط زر الإضافة بجوار اليوم، ويُكتب أول الفترة وآخرها ومدة الكشف لكل مريض. ثم يسأل النظام قبل الحفظ عن اليوم والساعتين والمدة.</p>
  <aside class="values"><h4>الفترة المضافة</h4><dl>
    <dt>اليوم</dt><dd>الثلاثاء</dd>
    <dt>من · إلى</dt><dd><span class="ltr">14:00</span> · <span class="ltr">21:00</span></dd>
    <dt>مدة الكشف</dt><dd>15 دقيقة</dd>
  </dl></aside>
  <figure><img src="img/15-sessions.png" alt=""><figcaption><span class="fn">الشكل 14</span>أيام التواجد: يوم الثلاثاء فيه الآن فترتان، الصباحية والمسائية.</figcaption></figure>
  <p>وجاء المريض بلا موعد، فسُجّل حضوره من مكتب الاستقبال كما في الحالة الأولى: يُختار الطبيب وأول موعد فارغ، ونوع الزيارة «جديدة». يأخذ المريض رقمه في الدور، ويقول شباك المسار إن خطوته التالية الكشف عند الطبيب. فيُضغط <b class="ui">ابقَ هنا</b>، لأن التأمين يُتحقَّق منه قبل أن يدخل.</p>
  <p class="note">بطاقة المريض في مكتب الاستقبال تعرض زيارة <b>اليوم</b>. فإن سُجّل الحضور في يوم ولم يُكشف على المريض فيه، لا تُفتح تلك الزيارة من البطاقة في اليوم التالي، ويُسجَّل للمريض حضور جديد.</p>
  <p>في خطوة <b class="ui">التأمين</b> من خطوات تسجيل الحضور يظهر اسم الشركة ورقم الوثيقة، وتحتهما زر <b class="ui">التأمين لهذه الزيارة</b>.</p>
  <figure class="tall"><img src="img/16-desk-insured.png" alt=""><figcaption><span class="fn">الشكل 15</span>بطاقة المريض: موعد اليوم مع الطبيب، وزر «التأمين لهذه الزيارة» تحت سطر شركة التأمين.</figcaption></figure>
  <p>يفتح الزر شباكًا يعرض الجهة الدافعة للزيارة، وخدماتها وأسعارها، وتقديرًا لما على المريض. وفي أسفله <b class="ui">تسجيل التحقق</b>. والقرار يأخذ سطرًا كاملًا حتى يُقرأ رقم الوثيقة كله. أما قائمة طريقة التحقق فتُفتح فارغة، فلا يُحفظ تحقق بطريقة لم يخترها أحد. وإن كان التحقق ببوابة الشركة أو بالهاتف، فلا بد من مرجع الشركة. وكل ناقص يُقال تحت خانته، ثم يسأل النظام: «تسجيل التحقق من التأمين: مؤمَّن عليه — مجموعة الخليج للتأمين · GIG-A-778812، والتحقق عن طريق بوابة شركة التأمين؟».</p>
  <aside class="values"><h4>ما يُسجَّل</h4><dl>
    <dt>القرار</dt><dd>مؤمَّن عليه — مجموعة الخليج للتأمين · <span class="ltr">GIG-A-778812</span></dd>
    <dt>طريقة التحقق</dt><dd>بوابة شركة التأمين</dd>
    <dt>مرجع شركة التأمين</dt><dd class="ltr">GIG-ELG-55021</dd>
  </dl></aside>
  <p>وبعد الحفظ يُغلق الشباك وتتحدّث البطاقة. وإذا فُتح الشباك من جديد عرض آخر تحقق ومرجعه. فإن سُجّل التحقق مرة ثانية للزيارة نفسها، فالأحدث هو المعتمد. وكشف الباطنة بعشرين دينارًا، وقُدّر على المريض منه دينار وتسعمئة فلس، أي عشرة في المئة. أما حصته النهائية فتُعرف عند إغلاق فاتورة الزيارة.</p>
  <figure class="tall"><img src="img/17-coverage.png" alt=""><figcaption><span class="fn">الشكل 16</span>التأمين لهذه الزيارة: آخر تحقق ببوابة شركة التأمين ومرجعه، وتقدير حصة المريض.</figcaption></figure>
'''
EN = '''
  <p class="open"><span class="w">An</span> appointment is booked only within one of the doctor's sessions. Dr Khaled Hassan, the internist, worked only from eight in the morning to two in the afternoon, so his Tuesday had no free appointment left. A session is added on the doctor's page, in the card <b class="ui">Weekly presence</b>: the add button beside the day is pressed, and the start, the end and the minutes per patient are typed. Before saving, the system asks about the day, the two times and the minutes.</p>
  <aside class="values"><h4>The added session</h4><dl>
    <dt>Day</dt><dd>Tuesday</dd>
    <dt>From · to</dt><dd>14:00 · 21:00</dd>
    <dt>Minutes per patient</dt><dd>15</dd>
  </dl></aside>
  <figure><img src="img/en/15-sessions.png" alt=""><figcaption><span class="fn">Figure 14.</span>Weekly presence: Tuesday now has two sessions, the morning and the evening.</figcaption></figure>
  <p>The patient came without an appointment, so his arrival was recorded at the front desk as in case one: the doctor and the first free time are chosen, with the visit type “New”. The patient takes his queue number, and the journey window says his next step is the consultation. <b class="ui">Stay here</b> is pressed, because the insurance is checked before he goes in.</p>
  <p class="note">The patient card at the front desk shows <b>today's</b> visit. If an arrival is recorded one day and the patient is not seen that day, the card does not open that visit the next day, and a new arrival is recorded.</p>
  <p>In the step <b class="ui">Insurance</b> of the check-in steps, the insurer's name and the policy number appear, with the button <b class="ui">Insurance for this visit</b> beneath them.</p>
  <figure class="tall"><img src="img/en/16-desk-insured.png" alt=""><figcaption><span class="fn">Figure 15.</span>The patient card: today's appointment with the doctor, and “Insurance for this visit” under the insurer's line.</figcaption></figure>
  <p>The button opens a window showing the visit's payer, its services and prices, and an estimate of the patient's share. At its foot is <b class="ui">Record the verification</b>. The decision takes a whole row so the policy number is read in full. The verification method list opens empty, so no check is saved by a method nobody chose. A check through the insurer's portal or by phone needs the insurer's reference. Each missing field is named under itself, then the system asks: “Record the insurance verification: Insured — Gulf Insurance Group · GIG-A-778812, verified by Insurer's portal?”</p>
  <aside class="values"><h4>What is recorded</h4><dl>
    <dt>Decision</dt><dd>Insured — Gulf Insurance Group · GIG-A-778812</dd>
    <dt>Verified by</dt><dd>Insurer's portal</dd>
    <dt>Insurer's reference</dt><dd>GIG-ELG-55021</dd>
  </dl></aside>
  <p>Once saved, the window closes and the card is refreshed. Opened again, the window shows the last check and its reference. If the same visit is checked again, the latest check is the one that counts. The internal medicine consultation costs twenty dinars, and the patient's share was estimated at one dinar nine hundred fils, ten per cent. His final share is known when the visit's bill is closed.</p>
  <figure class="tall"><img src="img/en/17-coverage.png" alt=""><figcaption><span class="fn">Figure 16.</span>Insurance for this visit: the last check through the insurer's portal with its reference, and the patient's estimated share.</figcaption></figure>
'''
