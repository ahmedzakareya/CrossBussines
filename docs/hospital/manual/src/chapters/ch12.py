ID = 'ch12'
AR_NUM, EN_NUM, EN_NUM_TOC = 'الفصل الثاني عشر', 'CHAPTER TWELVE', 'Chapter 12'
AR_TITLE, EN_TITLE = 'الحالة الثانية: مريض مؤمَّن، تسجيله ووثيقته', 'Case two: an insured patient, his registration and policy'
AR_TOC, EN_TOC = 'الحالة الثانية: التسجيل ووثيقة التأمين', 'Case two: registration and the insurance policy'
AR_RUN, EN_RUN = 'الفصل الثاني عشر · مريض مؤمَّن', 'Chapter 12 · An insured patient'
AR_PATH = 'الطريق: <b>المرضى والاستقبال ← مكتب الاستقبال</b> للتسجيل، ثم <b>المالية والتأمين ← شركات التأمين والعقود</b> للوثيقة'
EN_PATH = 'The way: <b>Patients &amp; front desk › Front desk</b> to register, then <b>Finance &amp; insurance › Payers &amp; contracts</b> for the policy'
NOTE = (('تُضاف حالات العيادات الأخرى بعد أن تنجح خطواتها على النظام.', 'تُضاف بقية فصول الحالة الثانية، ثم حالات العيادات الأخرى، بعد أن تنجح خطواتها على النظام.'),
        ("The other clinics' cases join the book once their steps pass on the system.", "The rest of case two, then the other clinics' cases, join the book once their steps pass on the system."))
AR = '''
  <p class="open"><span class="w">الحالة</span> الأولى لم تمرّ بالأشعة ولا بالتأمين ولا بالتنويم، فجاءت الحالة الثانية لتمرّ بها. مريضها رجل في الثامنة والخمسين، مصاب بارتفاع ضغط الدم، ومؤمَّن لدى مجموعة الخليج للتأمين بالفئة A. جاء عيادة الباطنة يشكو كحة وحرارة وضيقًا في التنفس.</p>
  <p>يُسجَّل كما سُجّل مريض الحالة الأولى، بالتسجيل الكامل في مكتب الاستقبال. وخانة <b class="ui">وقّع المريض على الموافقة العامة</b> في آخر النافذة تُعلَّم حين يوقّع المريض: يمتلئ مربعها بالكحلي وتظهر فيه علامة صح بيضاء.</p>
  <aside class="values"><h4>ما يُكتب</h4><dl>
    <dt>الاسم بالعربية</dt><dd>سالم مبارك الرشيدي اختبار</dd>
    <dt>الاسم بالإنجليزية</dt><dd><span class="ltr">Salem Mubarak Alrashidi Test</span></dd>
    <dt>النوع · تاريخ الميلاد</dt><dd>ذكر · <span class="ltr">1968-03-20</span></dd>
    <dt>رقم الهوية · الجوال</dt><dd><span class="ltr">268032012345</span> · <span class="ltr">55234589</span></dd>
    <dt>الجنسية · فصيلة الدم</dt><dd>كويتي · <span class="ltr">A+</span></dd>
    <dt>الأمراض المزمنة</dt><dd>ارتفاع ضغط الدم</dd>
    <dt>جهة الاتصال للطوارئ</dt><dd>مبارك الرشيدي (الابن) · <span class="ltr">66234590</span></dd>
  </dl></aside>
  <p>أخذ المريض رقم الملف <span class="ltr">MRN-100033</span>. أما التأمين فلا يُسجَّل في نافذة التسجيل، بل في <b class="ui">وثائق المرضى</b> من شاشة شركات التأمين والعقود. يُختار المريض بالبحث باسمه أو برقم ملفه، ثم الجهة الدافعة، ويُكتب رقم العضوية والفئة ومدة السريان. وقبل الحفظ يُقال تحت كل خانة ناقصة ما ينقصها، ثم يسأل النظام: «حفظ وثيقة سالم مبارك الرشيدي اختبار لدى مجموعة الخليج للتأمين، رقم العضوية GIG-A-778812؟».</p>
  <aside class="values"><h4>ما يُكتب في الوثيقة</h4><dl>
    <dt>المريض</dt><dd class="ltr">MRN-100033</dd>
    <dt>الجهة الدافعة</dt><dd>مجموعة الخليج للتأمين (<span class="ltr">GIG</span>)</dd>
    <dt>رقم العضوية · الفئة</dt><dd><span class="ltr">GIG-A-778812</span> · <span class="ltr">A</span></dd>
    <dt>السريان</dt><dd><span class="ltr">2026-01-01</span> إلى <span class="ltr">2026-12-31</span></dd>
  </dl></aside>
  <p>ويكون المريض مغطًّى في يوم ما حين تكون وثيقته وعقد الجهة ساريين معًا في ذلك اليوم. وعقد مجموعة الخليج يجعل على المريض عشرة في المئة من كل خدمة، بحد أقصى خمسة وعشرين دينارًا. ويشترط موافقة مسبقة من الشركة على الأشعة والإجراءات.</p>
  <figure><img src="img/14-policy.png" alt=""><figcaption><span class="fn">الشكل 13</span>وثائق المرضى: وثيقة المريض لدى مجموعة الخليج للتأمين، وعمود «التغطية اليوم» يقول إنه مغطًّى.</figcaption></figure>
'''
EN = '''
  <p class="open"><span class="w">Case</span> one never passed through radiology, insurance or a ward stay, so case two was chosen to pass through all three. Its patient is a man of fifty-eight with hypertension, insured with Gulf Insurance Group in class A. He came to the internal medicine clinic with a cough, fever and shortness of breath.</p>
  <p>He is registered as the first patient was, with full registration at the front desk. The box <b class="ui">The patient signed the general consent</b> at the foot of the window is ticked when the patient signs: it fills with navy and shows a white tick.</p>
  <aside class="values"><h4>What to type</h4><dl>
    <dt>Name in Arabic</dt><dd><span dir="rtl">سالم مبارك الرشيدي اختبار</span></dd>
    <dt>Name in English</dt><dd>Salem Mubarak Alrashidi Test</dd>
    <dt>Sex · date of birth</dt><dd>Male · 1968-03-20</dd>
    <dt>ID number · mobile</dt><dd>268032012345 · 55234589</dd>
    <dt>Nationality · blood group</dt><dd>Kuwaiti · A+</dd>
    <dt>Chronic conditions</dt><dd>Hypertension</dd>
    <dt>Emergency contact</dt><dd>Mubarak Alrashidi (son) · 66234590</dd>
  </dl></aside>
  <p>The patient received file number MRN-100033. Insurance is not entered in the registration window but under <b class="ui">Patient policies</b>, on the payers and contracts screen. The patient is found by name or file number, then the payer is chosen, and the member number, class and validity are typed. Before saving, each missing field is named under itself, then the system asks: “Save the policy of Salem Mubarak Alrashidi Test with Gulf Insurance Group, member no. GIG-A-778812?”</p>
  <aside class="values"><h4>The policy</h4><dl>
    <dt>Patient</dt><dd>MRN-100033</dd>
    <dt>Payer</dt><dd>Gulf Insurance Group (GIG)</dd>
    <dt>Member no. · class</dt><dd>GIG-A-778812 · A</dd>
    <dt>Valid</dt><dd>2026-01-01 to 2026-12-31</dd>
  </dl></aside>
  <p>A patient is covered on a day when both his policy and the payer's contract are valid that day. The Gulf Insurance contract leaves the patient ten per cent of each service, capped at twenty-five dinars, and asks for the insurer's prior approval of radiology and procedures.</p>
  <figure><img src="img/en/14-policy.png" alt=""><figcaption><span class="fn">Figure 13.</span>Patient policies: the patient's policy with Gulf Insurance Group, and the column “Covered today” saying he is covered.</figcaption></figure>
'''
